using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Two urgent alerts an evening for each person told, however many venues need somebody tonight.</summary>
[Collection("api")]
public sealed class UrgentAlertsOverHttpTests(Api api)
{
    /// <summary>Six in the evening in Kyiv on a winter day nothing else in the run comes near.</summary>
    private static readonly DateTime Evening = new(2034, 2, 7, 16, 0, 0, DateTimeKind.Utc);

    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private const string Title = "Срочно нужен человек";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    /// <summary>Stands where the push service does and writes down who was told what.</summary>
    private sealed class Pushes : IPushNotifier
    {
        private readonly ConcurrentQueue<(int User, string Title)> _sent = new();

        public Task NotifyAsync(
            int userId,
            Func<string, (string Title, string Body)> text,
            string url,
            CancellationToken ct,
            string? category = null)
        {
            _sent.Enqueue((userId, text("ru").Title));

            return Task.CompletedTask;
        }

        public int To(int user) => _sent.Count(push => push.User == user && push.Title == Title);
    }

    private (WebApplicationFactory<Program> Host, Hands Clock, Pushes Pushes) HostAt(DateTime utc)
    {
        var clock = new Hands(utc);
        var pushes = new Pushes();

        return (
            api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new AppClock(time: clock));
                services.AddSingleton<IPushNotifier>(pushes);
            })),
            clock,
            pushes);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<int> IdOfAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>()
            .Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct);
    }

    /// <summary>A venue of its own, needing somebody tonight.</summary>
    private async Task PostUrgentAsync(WebApplicationFactory<Program> host, string city, DateOnly date)
    {
        var (owner, _) = await api.SignInAsync("alertowner", host);

        var gig = await Read(await owner.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на розі",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен на вечір",
            details = (string?)null,
            date = date.ToString("yyyy-MM-dd"),
            start = "19:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city,
            slots = 1,
            urgent = true,
        }, Ct));

        Assert.True(gig.GetProperty("urgent").GetBoolean());
    }

    /// <summary>Somebody looking for bar work in the city.</summary>
    private async Task<int> SeekerAsync(WebApplicationFactory<Program> host, string city)
    {
        var (client, login) = await api.SignInAsync("alertseeker", host);

        await Read(await client.PutAsJsonAsync("/shifter/v1/gigs/seeker", new
        {
            categories = new[] { "bartender" },
            employment = "any",
            city,
            about = "Три роки за баром.",
            availability = "будь-коли",
            pay_amount = (decimal?)null,
            pay_period = (string?)null,
            phone = "+380 67 000 11 22",
            telegram = "@ready_tonight",
            is_active = true,
        }, Ct));

        return await IdOfAsync(login);
    }

    [Fact]
    public async Task Three_venues_in_one_evening_tell_a_seeker_twice_and_the_next_evening_starts_over()
    {
        var (host, clock, pushes) = HostAt(Evening);
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";
        DateOnly tonight = DateOnly.FromDateTime(Evening);

        int seeker = await SeekerAsync(host, city);
        int other = await SeekerAsync(host, city);

        // Three different venues, ten minutes apart: the old count was of the
        // venues' own alerts, so it never reached anybody.
        int late = 0;

        for (int venue = 0; venue < 3; venue++)
        {
            clock.Now = Evening.AddMinutes(10 * venue);

            // Somebody who starts looking just before the third listing has
            // heard of none yet: the count is of what each person was told,
            // not of how many listings went out.
            if (venue == 2) late = await SeekerAsync(host, city);

            await PostUrgentAsync(host, city, tonight);
        }

        Assert.Equal(2, pushes.To(seeker));
        Assert.Equal(2, pushes.To(other));
        Assert.Equal(1, pushes.To(late));

        // The next evening the count is a new one.
        clock.Now = Evening.AddDays(1);

        await PostUrgentAsync(host, city, tonight.AddDays(1));

        Assert.Equal(3, pushes.To(seeker));
        Assert.Equal(3, pushes.To(other));
        Assert.Equal(2, pushes.To(late));
    }
    /// <summary>A demonstration's listing is on nobody else's board, so nobody else is woken for it.</summary>
    [Fact]
    public async Task An_example_needing_somebody_tonight_wakes_nobody()
    {
        var (host, _, pushes) = HostAt(Evening);
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";
        DateOnly tonight = DateOnly.FromDateTime(Evening);

        int seeker = await SeekerAsync(host, city);

        var demo = host.CreateClient();

        demo.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        var started = await Read(await demo.PostAsync("/shifter/v1/demo", null, Ct));

        demo.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        var posted = await Read(await demo.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар «Дым»",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен на вечір",
            details = (string?)null,
            date = tonight.ToString("yyyy-MM-dd"),
            start = "19:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city,
            slots = 1,
            urgent = true,
        }, Ct));

        Assert.True(posted.GetProperty("urgent").GetBoolean());
        Assert.Equal(0, pushes.To(seeker));

        // The same listing from a real venue does reach them.
        await PostUrgentAsync(host, city, tonight);

        Assert.Equal(1, pushes.To(seeker));
    }
}
