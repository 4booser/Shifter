using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Serilog.Core;
using Serilog.Events;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The phone says which build it is, the log keeps it, and the server can tell an old build to update.</summary>
[Collection("api")]
public sealed class ClientVersionOverHttpTests(Api api)
{
    /// <summary>Whatever the log is handed, kept to be read back.</summary>
    private sealed class Seen : ILogEventSink
    {
        public readonly List<LogEvent> Events = [];

        public void Emit(LogEvent logEvent)
        {
            lock (Events) Events.Add(logEvent);
        }
    }

    [Fact]
    public async Task The_request_log_says_which_build_asked_the_site_as_well_as_the_phone_and_none_for_a_request_that_did_not_say()
    {
        var seen = new Seen();

        // Serilog takes its sinks from the container as well, so one put there
        // reads the very lines the console gets.
        using var host = api.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(seen)));

        var client = host.CreateClient();

        using (var named = new HttpRequestMessage(HttpMethod.Get, "/shifter/v1/client-policy"))
        {
            named.Headers.Add("X-Shifter-Client", "mobile/1.3.0+21 (android)");
            (await client.SendAsync(named)).EnsureSuccessStatusCode();
        }

        // The site names itself in the same header, by the commit it was built from.
        using (var site = new HttpRequestMessage(HttpMethod.Get, "/shifter/v1/status"))
        {
            site.Headers.Add("X-Shifter-Client", "web/3f2a1bc");
            (await client.SendAsync(site)).EnsureSuccessStatusCode();
        }

        (await client.GetAsync("/shifter/v1/auth/google/config")).EnsureSuccessStatusCode();

        // The line is written once the request has finished, which can be a
        // moment after the answer has reached the client.
        async Task<string> Line(string path)
        {
            for (var deadline = DateTime.UtcNow.AddSeconds(5); ; await Task.Delay(20))
            {
                lock (seen.Events)
                {
                    // The request's own line, not whatever else was logged while it ran.
                    var found = seen.Events.Where(entry =>
                        entry.Properties.ContainsKey("StatusCode")
                        && entry.Properties.TryGetValue("RequestPath", out var logged)
                        && logged.ToString() == $"\"{path}\"").ToList();

                    if (found.Count > 0 || DateTime.UtcNow > deadline) return Assert.Single(found).RenderMessage();
                }
            }
        }

        Assert.EndsWith("from \"mobile/1.3.0+21 (android)\"", await Line("/shifter/v1/client-policy"));
        Assert.EndsWith("from \"web/3f2a1bc\"", await Line("/shifter/v1/status"));
        Assert.EndsWith("from \"none\"", await Line("/shifter/v1/auth/google/config"));
    }

    [Fact]
    public async Task The_policy_names_both_phones_and_no_gate_where_none_is_set()
    {
        using var host = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ClientPolicy:Ios:MinSupported", "");
            builder.UseSetting("ClientPolicy:Ios:Latest", "");
            builder.UseSetting("ClientPolicy:Ios:StoreUrl", "");
        });

        var response = await host.CreateClient().GetAsync("/shifter/v1/client-policy");

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        foreach (string platform in new[] { "ios", "android" })
        {
            var policy = body.GetProperty(platform);

            Assert.Equal(JsonValueKind.Null, policy.GetProperty("min_supported").ValueKind);
            Assert.Equal(JsonValueKind.Null, policy.GetProperty("latest").ValueKind);
        }

        Assert.Equal(JsonValueKind.Null, body.GetProperty("ios").GetProperty("store_url").ValueKind);
        Assert.Equal(
            "https://play.google.com/store/apps/details?id=ink.shifter.app",
            body.GetProperty("android").GetProperty("store_url").GetString());
    }

    [Fact]
    public async Task The_policy_says_update_below_the_minimum_the_configuration_sets()
    {
        using var host = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ClientPolicy:Ios:MinSupported", "1.2.0");
            builder.UseSetting("ClientPolicy:Ios:Latest", "1.4.1");
            builder.UseSetting("ClientPolicy:Ios:StoreUrl", "https://apps.apple.com/app/id123456789");
            // A version the phone could not compare and a store page that is
            // not one both come out as nothing rather than as a gate.
            builder.UseSetting("ClientPolicy:Android:MinSupported", "1.2.0-beta");
            builder.UseSetting("ClientPolicy:Android:StoreUrl", "http://example.com/app");
        });

        // Anonymous: a build too old to sign in still has to hear it.
        var body = await host.CreateClient().GetFromJsonAsync<JsonElement>("/shifter/v1/client-policy");
        var ios = body.GetProperty("ios");
        var android = body.GetProperty("android");

        Assert.Equal("1.2.0", ios.GetProperty("min_supported").GetString());
        Assert.Equal("1.4.1", ios.GetProperty("latest").GetString());
        Assert.Equal("https://apps.apple.com/app/id123456789", ios.GetProperty("store_url").GetString());

        Assert.Equal(JsonValueKind.Null, android.GetProperty("min_supported").ValueKind);
        Assert.Equal(JsonValueKind.Null, android.GetProperty("store_url").ValueKind);
    }
}
