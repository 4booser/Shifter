using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using WebPush;

using Xunit;

using PushSubscription = Shifter.Domain.Entities.PushSubscription;

namespace Shifter.Api.Tests;

/// <summary>
/// The evening pass, against the real database, while a subscription goes
/// away in the middle of it: unsubscribed, or pushed out by a newer browser.
/// The pass used to mark every row in memory and save them all at the end, so
/// that one missing row failed the save, no mark landed, and the next minute
/// sent everybody the same notice again.
/// </summary>
[Collection("api")]
public sealed class PushPassOverDatabaseTests(Api api)
{
    /// <summary>Seven minutes past seven in the evening in Kyiv, summer time.</summary>
    private static readonly DateTimeOffset Evening = new(2031, 6, 10, 16, 7, 0, TimeSpan.Zero);

    private static readonly DateOnly Tomorrow = new(2031, 6, 11);

    /// <summary>Seven minutes past ten in the morning in Kyiv, when payday news goes out; a day no other test here touches.</summary>
    private static readonly DateTimeOffset Morning = new(2031, 7, 14, 7, 7, 0, TimeSpan.Zero);

    private static readonly DateOnly MorningDay = new(2031, 7, 14);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Where the push services would be. Keeps who was sent what, and lets the test act at the first send to one of its own.</summary>
    private sealed class Wire(Func<HttpRequestMessage, string> whom, string answer, HttpStatusCode status) : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Sent = new();

        /// <summary>Whose sends the test is watching: the table holds other tests' rows too.</summary>
        public string[] Mine = [];

        public Func<string, Task>? First;

        /// <summary>How long a send takes, so that two passes running at once are both in the middle of the list together.</summary>
        public TimeSpan Slow = TimeSpan.Zero;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string who = whom(request);

            Sent.Enqueue(who);

            if (Slow > TimeSpan.Zero) await Task.Delay(Slow, ct);

            if (Mine.Contains(who) && Interlocked.Exchange(ref First, null) is { } first) await first(who);

            return new HttpResponseMessage(status) { Content = new StringContent(answer) };
        }
    }

    private sealed class Factory(HttpMessageHandler wire) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(wire, disposeHandler: false);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>The application without its own scheduler, so only the passes the test runs are run.</summary>
    private WebApplicationFactory<Program> Host(Action<IServiceCollection>? more = null)
        => api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Remove(services.Single(
                entry => !entry.IsKeyedService && entry.ImplementationType == typeof(PushScheduler)));

            more?.Invoke(services);
        }));

    /// <summary>Somebody with a shift planned for tomorrow, which is what the evening notice is about.</summary>
    private Task<int> PlannedAsync(WebApplicationFactory<Program> host, string who) => PlannedOnAsync(host, who, Tomorrow);

    /// <summary>Somebody with a shift planned on <paramref name="day"/>.</summary>
    private async Task<int> PlannedOnAsync(WebApplicationFactory<Program> host, string who, DateOnly day)
    {
        var (client, login) = await api.SignInAsync(who, host);

        var shift = (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }))).GetProperty("id").GetInt32();

        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{day:yyyy-MM-dd}", new
        {
            shifts = new[] { new { shift_id = shift, worked = false } },
            sales = Array.Empty<object>(),
        }));

        return await InDbAsync(host, db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct));
    }

    /// <summary>
    /// The pay schedule, as the payday notice reads it: one of the watched
    /// person's places is due today, and the first time it is asked it fails,
    /// the way a query does when the database stumbles. Everybody else's rows
    /// in the table have nothing due.
    /// </summary>
    private sealed class Payday : IReconciliationHandler
    {
        public int Watched;

        private int _failed;

        public Task<PayslipCheckDto> CheckAsync(
            int userId, int locationId, DateOnly on, CancellationToken ct, string? stream = null)
            => throw new NotSupportedException();

        public Task<ReconciliationDto> BuildAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
        {
            if (userId == Watched && Interlocked.Exchange(ref _failed, 1) == 0)
                throw new InvalidOperationException("The pay schedule could not be read");

            PayPeriodDto[] periods = userId == Watched
                ? [new PayPeriodDto(1, "Кафе", "#000000", from, to, to.AddDays(-1), 1000m, 0m, -1000m, 10, "due", 0)]
                : [];

            return Task.FromResult(new ReconciliationDto(periods, [], 0m, 0m, []));
        }
    }

    private static async Task<T> InDbAsync<T>(WebApplicationFactory<Program> host, Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    [Fact]
    public async Task A_browser_gone_in_the_middle_of_a_pass_is_not_sent_to_and_the_rest_are_not_sent_twice()
    {
        await using var host = Host();

        int user = await PlannedAsync(host, "pushgone");

        string[] endpoints = Enumerable.Range(0, 3)
            .Select(_ => $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}")
            .ToArray();

        await InDbAsync(host, db =>
        {
            db.PushSubscriptions.AddRange(endpoints.Select(endpoint => new PushSubscription
            {
                UserId = user,
                Endpoint = endpoint,
                P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
                Auth = "tBHItJI5svbpez7KI4CCXg",
                TimeZone = "Europe/Kyiv",
                Language = "ru",
                NotifyTomorrow = true,
                NotifyAt = "19:00",
                CreatedAt = DateTime.UtcNow,
            }));

            return db.SaveChangesAsync(Ct);
        });

        var wire = new Wire(request => request.RequestUri!.ToString(), "", HttpStatusCode.Created) { Mine = endpoints };
        string? removed = null;

        // At the first notice of the three, one of the two still to come is
        // unsubscribed.
        wire.First = async first =>
        {
            removed = endpoints.Last(endpoint => endpoint != first);

            await InDbAsync(host, db => db.PushSubscriptions.Where(row => row.Endpoint == removed).ExecuteDeleteAsync(Ct));
        };

        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        using var sender = new PushSender(
            Options.Create(new PushOptions { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey }),
            NullLogger<PushSender>.Instance,
            wire);

        var scheduler = new PushScheduler(
            host.Services.GetRequiredService<IServiceScopeFactory>(), sender, NullLogger<PushScheduler>.Instance);

        await scheduler.PassAsync(Evening, Ct);

        string[] mine = wire.Sent.Where(endpoints.Contains).ToArray();

        Assert.NotNull(removed);
        Assert.DoesNotContain(removed, mine);
        Assert.Equal(endpoints.Where(endpoint => endpoint != removed).Order(), mine.Order());

        // A minute later: everybody still there was told already today.
        await scheduler.PassAsync(Evening.AddMinutes(1), Ct);

        Assert.Equal(mine.Length, wire.Sent.Count(endpoints.Contains));
    }

    [Fact]
    public async Task A_phone_gone_in_the_middle_of_a_pass_is_not_sent_to_and_the_rest_are_not_sent_twice()
    {
        var wire = new Wire(
            request => JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
                .RootElement[0].GetProperty("to").GetString()!,
            """{"data":[{"status":"ok"}]}""",
            HttpStatusCode.OK);

        await using var host = Host(services => services.AddSingleton<IHttpClientFactory>(new Factory(wire)));

        int user = await PlannedAsync(host, "phonegone");

        string[] tokens = Enumerable.Range(0, 3)
            .Select(_ => $"ExponentPushToken[{Guid.NewGuid():N}]")
            .ToArray();

        await InDbAsync(host, db =>
        {
            db.DeviceTokens.AddRange(tokens.Select(token => new DeviceToken
            {
                UserId = user,
                Token = token,
                Platform = "ios",
                NotifyTomorrow = true,
                NotifyPayday = false,
                NotifyUnclosed = false,
            }));

            return db.SaveChangesAsync(Ct);
        });

        string? removed = null;

        wire.Mine = tokens;
        wire.First = async first =>
        {
            removed = tokens.Last(token => token != first);

            await InDbAsync(host, db => db.DeviceTokens.Where(row => row.Token == removed).ExecuteDeleteAsync(Ct));
        };

        // Only the phones are asked; the browser channel has no keys here.
        var scheduler = new PushScheduler(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<PushSender>(),
            NullLogger<PushScheduler>.Instance);

        await scheduler.PhonesAsync(Evening, Ct);

        string[] mine = wire.Sent.Where(tokens.Contains).ToArray();

        Assert.NotNull(removed);
        Assert.DoesNotContain(removed, mine);
        Assert.Equal(tokens.Where(token => token != removed).Order(), mine.Order());

        await scheduler.PhonesAsync(Evening.AddMinutes(1), Ct);

        Assert.Equal(mine.Length, wire.Sent.Count(tokens.Contains));
    }

    /// <summary>A day no other test here touches: twenty past seven in the evening in Kyiv.</summary>
    private static readonly DateTimeOffset OtherEvening = new(2031, 8, 20, 16, 20, 0, TimeSpan.Zero);

    [Fact]
    public async Task Two_processes_passing_over_the_browsers_at_once_send_each_notice_once()
    {
        await using var host = Host();

        int user = await PlannedOnAsync(host, "pushtwice", new DateOnly(2031, 8, 21));

        string[] endpoints = Enumerable.Range(0, 6)
            .Select(_ => $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}")
            .ToArray();

        await InDbAsync(host, db =>
        {
            db.PushSubscriptions.AddRange(endpoints.Select(endpoint => new PushSubscription
            {
                UserId = user,
                Endpoint = endpoint,
                P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
                Auth = "tBHItJI5svbpez7KI4CCXg",
                TimeZone = "Europe/Kyiv",
                Language = "ru",
                NotifyTomorrow = true,
                NotifyAt = "19:00",
                CreatedAt = DateTime.UtcNow,
            }));

            return db.SaveChangesAsync(Ct);
        });

        var wire = new Wire(request => request.RequestUri!.ToString(), "", HttpStatusCode.Created)
        {
            Mine = endpoints,
            Slow = TimeSpan.FromMilliseconds(40),
        };

        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        using var sender = new PushSender(
            Options.Create(new PushOptions { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey }),
            NullLogger<PushSender>.Instance,
            wire);

        // Two schedulers, as two processes would each have, over one database.
        PushScheduler Scheduler() => new(
            host.Services.GetRequiredService<IServiceScopeFactory>(), sender, NullLogger<PushScheduler>.Instance);

        await Task.WhenAll(Scheduler().PassAsync(OtherEvening, Ct), Scheduler().PassAsync(OtherEvening, Ct));

        Assert.Equal(endpoints.Order(), wire.Sent.Where(endpoints.Contains).Order());
    }

    [Fact]
    public async Task Two_processes_passing_over_the_phones_at_once_send_each_notice_once()
    {
        var wire = new Wire(
            request => JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())
                .RootElement[0].GetProperty("to").GetString()!,
            """{"data":[{"status":"ok"}]}""",
            HttpStatusCode.OK)
        {
            Slow = TimeSpan.FromMilliseconds(40),
        };

        await using var host = Host(services => services.AddSingleton<IHttpClientFactory>(new Factory(wire)));

        int user = await PlannedOnAsync(host, "phonetwice", new DateOnly(2031, 8, 21));

        string[] tokens = Enumerable.Range(0, 6)
            .Select(_ => $"ExponentPushToken[{Guid.NewGuid():N}]")
            .ToArray();

        wire.Mine = tokens;

        await InDbAsync(host, db =>
        {
            db.DeviceTokens.AddRange(tokens.Select(token => new DeviceToken
            {
                UserId = user,
                Token = token,
                Platform = "ios",
                NotifyTomorrow = true,
                NotifyPayday = false,
                NotifyUnclosed = false,
            }));

            return db.SaveChangesAsync(Ct);
        });

        PushScheduler Scheduler() => new(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<PushSender>(),
            NullLogger<PushScheduler>.Instance);

        await Task.WhenAll(Scheduler().PhonesAsync(OtherEvening, Ct), Scheduler().PhonesAsync(OtherEvening, Ct));

        Assert.Equal(tokens.Order(), wire.Sent.Where(tokens.Contains).Order());
    }

    [Fact]
    public async Task A_notice_whose_preparation_fails_is_sent_by_a_later_pass_and_the_rest_are_served_meanwhile()
    {
        var payday = new Payday();

        await using var host = Host(services => services.AddScoped<IReconciliationHandler>(_ => payday));

        var (_, login) = await api.SignInAsync("pushfails", host);

        payday.Watched = await InDbAsync(host, db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct));

        string[] endpoints = Enumerable.Range(0, 2)
            .Select(_ => $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}")
            .ToArray();

        await InDbAsync(host, db =>
        {
            db.PushSubscriptions.AddRange(endpoints.Select(endpoint => new PushSubscription
            {
                UserId = payday.Watched,
                Endpoint = endpoint,
                P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
                Auth = "tBHItJI5svbpez7KI4CCXg",
                TimeZone = "Europe/Kyiv",
                Language = "ru",
                NotifyPayday = true,
                NotifyAt = "19:00",
                CreatedAt = DateTime.UtcNow,
            }));

            return db.SaveChangesAsync(Ct);
        });

        var wire = new Wire(request => request.RequestUri!.ToString(), "", HttpStatusCode.Created) { Mine = endpoints };

        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        using var sender = new PushSender(
            Options.Create(new PushOptions { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey }),
            NullLogger<PushSender>.Instance,
            wire);

        var scheduler = new PushScheduler(
            host.Services.GetRequiredService<IServiceScopeFactory>(), sender, NullLogger<PushScheduler>.Instance);

        // Caught here the way the timer catches it, so that what the next
        // pass does is still seen.
        var thrown = await Record.ExceptionAsync(() => scheduler.PassAsync(Morning, Ct));

        string[] first = wire.Sent.Where(endpoints.Contains).ToArray();

        var marks = await InDbAsync(host, db => db.PushSubscriptions
            .Where(row => endpoints.Contains(row.Endpoint))
            .ToDictionaryAsync(row => row.Endpoint, row => row.PaydaySentOn, Ct));

        // The pass after it, a minute later and still inside the window.
        await scheduler.PassAsync(Morning.AddMinutes(1), Ct);

        string[] all = wire.Sent.Where(endpoints.Contains).ToArray();

        // The other subscription was told in the first pass, the failed one
        // was not and kept no mark, and the next pass told it, once.
        var served = Assert.Single(first);
        var failed = endpoints.Single(endpoint => endpoint != served);

        Assert.Equal(MorningDay, marks[served]);
        Assert.Null(marks[failed]);
        Assert.Equal(endpoints.Order(), all.Order());
        Assert.Null(thrown);
    }

    /// <summary>A clock that stays where it is put.</summary>
    private sealed class Stopped(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task A_document_reminder_counts_the_days_left_on_the_clock_of_the_browser_it_goes_to()
    {
        // Seven past ten in the morning on Kiritimati, fourteen hours ahead of
        // UTC, when the document notice goes out there. In New York, in Kyiv
        // and in UTC it is still the day before, so only the browser's own
        // clock gives the date the notice is about.
        var islandMorning = new DateTimeOffset(2031, 8, 19, 20, 7, 0, TimeSpan.Zero);
        var clock = new Stopped(islandMorning);

        await using var host = Host(services => services.AddSingleton(new AppClock(time: clock)));

        var (_, login) = await api.SignInAsync("pushpapers", host);
        int user = await InDbAsync(host, db => db.Users.Where(row => row.Login == login).Select(row => row.Id).SingleAsync(Ct));
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";

        await InDbAsync(host, db =>
        {
            // A week left on the island's date, eight anywhere else.
            db.Documents.Add(new WorkDocument { UserId = user, Name = "Медкнижка", ExpiresOn = new DateOnly(2031, 8, 27) });

            db.PushSubscriptions.Add(new PushSubscription
            {
                UserId = user,
                Endpoint = endpoint,
                P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
                Auth = "tBHItJI5svbpez7KI4CCXg",
                TimeZone = "Pacific/Kiritimati",
                Language = "ru",
                NotifyDocuments = true,
                NotifyAt = "19:00",
                CreatedAt = DateTime.UtcNow,
            });

            // The newest phone is in New York, and it is the zone the person
            // is otherwise taken to be in.
            db.DeviceTokens.Add(new DeviceToken
            {
                UserId = user,
                Token = $"ExponentPushToken[{Guid.NewGuid():N}]",
                Platform = "ios",
                TimeZone = "America/New_York",
                LastSeenAt = DateTime.UtcNow,
            });

            return db.SaveChangesAsync(Ct);
        });

        var wire = new Wire(request => request.RequestUri!.ToString(), "", HttpStatusCode.Created) { Mine = [endpoint] };

        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        using var sender = new PushSender(
            Options.Create(new PushOptions { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey }),
            NullLogger<PushSender>.Instance,
            wire);

        var scheduler = new PushScheduler(
            host.Services.GetRequiredService<IServiceScopeFactory>(), sender, NullLogger<PushScheduler>.Instance);

        // The morning before, eight days are left there: nothing to say.
        clock.Now = islandMorning.AddDays(-1);
        await scheduler.PassAsync(clock.Now, Ct);

        Assert.DoesNotContain(endpoint, wire.Sent);

        // The morning a week is left there, the browser there is told.
        clock.Now = islandMorning;
        await scheduler.PassAsync(clock.Now, Ct);

        Assert.Single(wire.Sent, sent => sent == endpoint);
    }
}
