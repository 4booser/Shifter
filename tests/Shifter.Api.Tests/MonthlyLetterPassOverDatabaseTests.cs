using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Mail;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The month's letter, against the real database, sent by two processes at
/// once: a second replica, or a pass that started before the last one ended.
/// Each read the same list of people still waiting and stamped them with a
/// plain save, so both wrote to everybody on it.
/// </summary>
[Collection("api")]
public sealed class MonthlyLetterPassOverDatabaseTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The third of the month, mid-morning: the letter about October goes out.</summary>
    private static readonly DateTime Morning = new(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>Where the mail provider would be. Keeps who was written to, and takes its time about each letter.</summary>
    private sealed class Provider : HttpMessageHandler, IHttpClientFactory
    {
        public readonly ConcurrentQueue<string> To = new();

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));

            To.Enqueue(body.RootElement.GetProperty("to")[0].GetString()!);

            // So that two passes are both in the middle of the list together.
            await Task.Delay(TimeSpan.FromMilliseconds(40), ct);

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = "sent" }) };
        }
    }

    private WebApplicationFactory<Program> Host(Provider provider)
        => api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Mail:ApiKey", "a-key-nobody-honours");
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(provider));
        });

    /// <summary>Somebody who asked for the letter and worked a day in October, so there is something to write about.</summary>
    private async Task<string> ReaderAsync(WebApplicationFactory<Program> host, string who)
    {
        var (client, login) = await api.SignInAsync(who, host);

        var shift = (await (await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetInt32();

        var day = await client.PutAsJsonAsync("/shifter/v1/days/2026-10-14", new
        {
            shifts = new[] { new { shift_id = shift, worked = true } },
            sales = Array.Empty<object>(),
        }, Ct);

        Assert.True(day.IsSuccessStatusCode, await day.Content.ReadAsStringAsync(Ct));

        string email = $"{login}@letters.test";

        using var scope = host.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Login == login)
            .ExecuteUpdateAsync(set => set
                .SetProperty(user => user.Email, email)
                .SetProperty(user => user.MonthlyLetter, true), Ct);

        return email;
    }

    [Fact]
    public async Task Two_processes_passing_at_once_write_to_each_reader_once()
    {
        var provider = new Provider();
        await using var host = Host(provider);

        var readers = new List<string>();

        for (var reader = 0; reader < 4; reader += 1) readers.Add(await ReaderAsync(host, "letter"));

        // Two services, as two processes would each have, over one database.
        MonthlyLetterService Service() => new(host.Services.GetRequiredService<IServiceScopeFactory>());

        await Task.WhenAll(Service().PassAsync(Morning, Ct), Service().PassAsync(Morning, Ct));

        Assert.Equal(readers.Order(), provider.To.Where(readers.Contains).Order());

        // And a pass an hour later finds every one of them written to already.
        await Service().PassAsync(Morning.AddHours(1), Ct);

        Assert.Equal(readers.Count, provider.To.Count(readers.Contains));
    }
}
