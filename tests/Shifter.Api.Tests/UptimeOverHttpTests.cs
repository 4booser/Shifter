using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The status page's uptime counts from the start of the process, not from whoever asked first.</summary>
[Collection("api")]
public sealed class UptimeOverHttpTests(Api api)
{
    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> UptimeAsync(HttpClient client)
    {
        var status = await client.GetFromJsonAsync<JsonElement>("/shifter/v1/status", Ct);

        return status.GetProperty("uptime_seconds").GetInt64();
    }

    [Fact]
    public async Task The_first_look_at_the_status_hours_after_the_start_says_hours()
    {
        var clock = new Hands(new DateTime(2033, 1, 15, 3, 0, 0, DateTimeKind.Utc));

        using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(new AppClock(time: clock))));

        // The host starts here, and nobody asks it anything for five hours:
        // a deploy in the night, before anybody opens the app.
        using var client = host.CreateClient();

        clock.Now = clock.Now.AddHours(5);

        long first = await UptimeAsync(client);

        Assert.InRange(first, 5 * 3600, 5 * 3600 + 60);

        // And the count goes on from there rather than from that first look.
        clock.Now = clock.Now.AddMinutes(10);

        Assert.InRange(await UptimeAsync(client), 5 * 3600 + 600, 5 * 3600 + 660);
    }
}
