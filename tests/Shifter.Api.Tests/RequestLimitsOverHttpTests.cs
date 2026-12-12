using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Assistant;
using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>How often things may be asked, over real HTTP and at the numbers a deployment runs with. Each limit is in force on the routes that name it; the general one stands beside them and not in their place.</summary>
[Collection("api")]
public sealed class RequestLimitsOverHttpTests(Api api)
{
    private const string Password = "Integration1@x";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static HttpClient From(WebApplicationFactory<Program> host, string address)
    {
        var client = host.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        return client;
    }

    /// <summary>A refusal by a limit: the status, the wait it names, and the envelope every other error arrives in.</summary>
    private static async Task AssertRefusedAsync(HttpResponseMessage response, TimeSpan window, string what)
    {
        Assert.True(
            response.StatusCode == HttpStatusCode.TooManyRequests,
            $"{what}: expected a refusal, got {(int)response.StatusCode}");

        TimeSpan? wait = response.Headers.RetryAfter?.Delta;

        Assert.True(wait is not null, $"{what}: a refusal with no Retry-After leaves the client to guess");

        // What is left of the window, which this soon after it opened is
        // most of it and never more. Most rather than nearly all: a machine
        // with other things to do can take seconds over ten requests.
        Assert.InRange(wait.Value, window * 0.5, window);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", body.GetProperty("error").GetString());
        Assert.Equal("rate.limited", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
    }

    private static Task<HttpResponseMessage> KnockAsync(HttpClient client, string login) =>
        client.PostAsJsonAsync("/shifter/v1/auth/user/login", new { login, password = "WrongWrong1@" });

    private static string Nobody() => $"nobody{Random.Shared.Next(100_000, 999_999)}";

    // ==== The host itself ====

    /// <summary>Everything below is only worth something if the numbers in force are the shipped ones.</summary>
    [Fact]
    public async Task The_host_these_run_on_has_no_limit_set_by_hand()
    {
        await using var host = api.WithShippedLimits();

        var configuration = host.Services.GetRequiredService<IConfiguration>();

        Assert.DoesNotContain(
            configuration.GetSection("RateLimits").GetChildren(),
            setting => !string.IsNullOrEmpty(setting.Value));

        // Whereas the host everything else runs on does raise them, which is
        // why nothing else would notice a limit that had stopped working.
        Assert.Equal("100000", api.Services.GetRequiredService<IConfiguration>()["RateLimits:AuthPerMinute"]);
    }

    // ==== Where each limit is named ====

    /// <summary>The whole table, read from the routes as the limiter reads them: the last limit named on a route is the one in force there. A route that gains or loses a limit shows up here, and so does anything that names a limit on every route at once.</summary>
    [Fact]
    public void Every_route_answers_to_the_limit_it_names_and_no_other()
    {
        string[] expected =
        [
            "DELETE shifter/v1/account → auth",
            "DELETE shifter/v1/account/google → auth",
            "GET feed/{token}.ics → feed",
            "GET shifter/v1/account/export → auth",
            "GET shifter/v1/assistant/report → assistant",
            "GET shifter/v1/gigs/photos/{key:length(32)} → gig-photo",
            "GET shifter/v1/gigs/seekers/{id:int}/contact → contact",
            "POST shifter/v1/account/google → auth",
            "POST shifter/v1/assistant/ask → assistant",
            "POST shifter/v1/auth/2fa/disable → auth",
            "POST shifter/v1/auth/2fa/enable → auth",
            "POST shifter/v1/auth/2fa/setup → auth",
            "POST shifter/v1/auth/google → auth",
            "POST shifter/v1/auth/password/forgot → auth",
            "POST shifter/v1/auth/password/reset → auth",
            "POST shifter/v1/auth/user/login → auth",
            "POST shifter/v1/auth/user/login/2fa → auth",
            "POST shifter/v1/auth/user/register → auth",
            "POST shifter/v1/gigs/blocks → gig-report",
            "POST shifter/v1/gigs/reports → gig-report",
            "POST shifter/v1/gigs/{id:int}/invite/{inviteeUserId:int} → contact",
            "POST shifter/v1/gigs/{id:int}/respond → contact",
            "POST shifter/v1/gigs/{id:int}/respond/open → contact",
            "POST shifter/v1/gigs/{id:int}/reviews → contact",
            "POST shifter/v1/import/receipt → assistant",
            "POST shifter/v1/import/schedule → assistant",
            "POST shifter/v1/status/client-error → client-error",
            "POST shifter/v1/status/csp → csp",
            "POST shifter/v1/status/seen → seen",
            "POST shifter/v1/teams/join → team-join",
            "POST shifter/v1/telegram/link-code → telegram",
            "PUT shifter/v1/account/avatar/email → email",
            "PUT shifter/v1/account/password → auth",
        ];

        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .ToArray();

        Assert.True(routes.Length > 100, "the routes were not found, so nothing was checked");

        // Both consent routes are there, and so, by the table, under the
        // general limit alone.
        Assert.Equal(
            ["GET", "PUT"],
            routes
                .Where(endpoint => endpoint.RoutePattern.RawText == "shifter/v1/account/consents")
                .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)
                .Order(StringComparer.Ordinal)
                .ToArray());

        string[] named = routes
            .Select(endpoint => (
                Route: endpoint,
                Limit: endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName))
            .Where(entry => entry.Limit is not null)
            .SelectMany(entry => entry.Route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} {entry.Route.RoutePattern.RawText} → {entry.Limit}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), named);

        // Switched off for a route is switched off for the general limit too.
        Assert.DoesNotContain(
            routes, endpoint => endpoint.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null);
    }

    // ==== Signing in ====

    [Fact]
    public async Task The_eleventh_sign_in_attempt_in_a_minute_from_one_address_is_refused()
    {
        await using var host = api.WithShippedLimits();

        var caller = From(host, Api.SomeAddress());

        // Ten different logins, so nothing here is the lock on one of them.
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var answer = await KnockAsync(caller, Nobody());

            Assert.True(
                answer.StatusCode == HttpStatusCode.Unauthorized,
                $"attempt {attempt} answered {(int)answer.StatusCode}");
        }

        await AssertRefusedAsync(await KnockAsync(caller, Nobody()), Minute, "the eleventh attempt");

        // Counted per address: somebody elsewhere is not who was refused.
        var neighbour = From(host, Api.SomeAddress());

        Assert.Equal(HttpStatusCode.Unauthorized, (await KnockAsync(neighbour, Nobody())).StatusCode);
    }

    /// <summary>An IPv6 subscriber holds a whole /64 and may call from any address in it, so the attempts are counted for the /64.</summary>
    [Fact]
    public async Task Sign_in_attempts_from_one_ipv6_network_are_counted_together()
    {
        await using var host = api.WithShippedLimits();

        string network = $"2001:db8:{Random.Shared.Next(0x1000, 0xffff):x}";

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var answer = await KnockAsync(From(host, $"{network}:7::{attempt:x}"), Nobody());

            Assert.True(
                answer.StatusCode == HttpStatusCode.Unauthorized,
                $"attempt {attempt} answered {(int)answer.StatusCode}");
        }

        await AssertRefusedAsync(
            await KnockAsync(From(host, $"{network}:7:1:2:3:4"), Nobody()), Minute, "the eleventh from one /64");

        // The next /64 over is somebody else.
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await KnockAsync(From(host, $"{network}:8::1"), Nobody())).StatusCode);
    }

    /// <summary>Each of these takes a password, a code or a token, or sends one out, and each is counted. They share the count as well: ten tries a minute is ten of anything.</summary>
    [Theory]
    [InlineData("POST", "/shifter/v1/auth/user/register")]
    [InlineData("POST", "/shifter/v1/auth/user/login")]
    [InlineData("POST", "/shifter/v1/auth/user/login/2fa")]
    [InlineData("POST", "/shifter/v1/auth/password/forgot")]
    [InlineData("POST", "/shifter/v1/auth/password/reset")]
    [InlineData("POST", "/shifter/v1/auth/google")]
    [InlineData("POST", "/shifter/v1/auth/2fa/setup")]
    [InlineData("POST", "/shifter/v1/auth/2fa/enable")]
    [InlineData("POST", "/shifter/v1/auth/2fa/disable")]
    [InlineData("PUT", "/shifter/v1/account/password")]
    [InlineData("POST", "/shifter/v1/account/google")]
    [InlineData("DELETE", "/shifter/v1/account/google")]
    [InlineData("DELETE", "/shifter/v1/account")]
    [InlineData("GET", "/shifter/v1/account/export")]
    public async Task A_route_that_handles_a_credential_is_counted_among_sign_in_attempts(string method, string path)
    {
        await using var host = api.WithShippedLimits();

        var caller = From(host, Api.SomeAddress());

        // Nine attempts at the door first: the count is one, whichever of
        // these routes it is spent on.
        for (var attempt = 1; attempt <= 9; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await KnockAsync(caller, Nobody())).StatusCode);

        Task<HttpResponseMessage> AskAsync() => caller.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method == "GET" ? null : JsonContent.Create(new { }),
        });

        var tenth = await AskAsync();

        Assert.True(
            tenth.StatusCode != HttpStatusCode.TooManyRequests,
            $"the tenth attempt was refused already ({method} {path})");

        await AssertRefusedAsync(await AskAsync(), Minute, $"{method} {path}");
    }

    /// <summary>The routes anybody may call count by the address called from, whoever the caller also says they are. A token is not what lets anybody in there, so having one is no reason to be counted apart.</summary>
    [Fact]
    public async Task At_a_route_open_to_anybody_the_count_is_the_address_whatever_token_comes_along()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();
        var caller = From(host, address);

        // Somebody with a session, arriving from that same address.
        var (signed, _) = await api.SignInAsync("limit-door", host, Api.SomeAddress());

        signed.DefaultRequestHeaders.Remove("X-Forwarded-For");
        signed.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        for (var attempt = 1; attempt <= 10; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await KnockAsync(caller, Nobody())).StatusCode);

        await AssertRefusedAsync(
            await KnockAsync(signed, Nobody()), Minute, "the eleventh attempt, with a token");

        await AssertRefusedAsync(
            await signed.PostAsJsonAsync(
                "/shifter/v1/auth/user/register",
                new { login = Nobody(), password = Password, first_name = "Тест", last_name = "Тестов" }),
            Minute,
            "registering, with a token");

        // The session itself is untouched by it: what it asks for by account
        // is counted by account.
        Assert.True((await signed.PostAsJsonAsync("/shifter/v1/auth/2fa/setup", new { })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Somebody_signed_in_is_counted_by_account_at_the_same_routes()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();
        var (first, _) = await api.SignInAsync("limit-code", host, address);

        // Asking for a second factor to be set up: a route with no lock of
        // its own, so whatever refuses here is this limit.
        Task<HttpResponseMessage> TryAsync(HttpClient client) =>
            client.PostAsJsonAsync("/shifter/v1/auth/2fa/setup", new { });

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var answer = await TryAsync(first);

            Assert.True(answer.IsSuccessStatusCode, $"attempt {attempt} answered {(int)answer.StatusCode}");
        }

        await AssertRefusedAsync(await TryAsync(first), Minute, "the eleventh");

        // The account, not the address: a colleague on the same network who
        // has done nothing is not refused for it.
        var (second, _) = await api.SignInAsync("limit-code2", host, Api.SomeAddress());

        second.DefaultRequestHeaders.Remove("X-Forwarded-For");
        second.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        Assert.True((await TryAsync(second)).IsSuccessStatusCode);
    }

    /// <summary>The export sits with the credential routes: ten a minute for the account that asks.</summary>
    [Fact]
    public async Task The_eleventh_export_in_a_minute_is_refused_and_reading_the_profile_is_not_counted_with_it()
    {
        await using var host = api.WithShippedLimits();

        var (client, _) = await api.SignInAsync("limit-export", host, Api.SomeAddress());

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var archive = await client.GetAsync("/shifter/v1/account/export");

            Assert.True(archive.IsSuccessStatusCode, $"export {attempt} answered {(int)archive.StatusCode}");
        }

        await AssertRefusedAsync(await client.GetAsync("/shifter/v1/account/export"), Minute, "the eleventh export");

        // Every page reads the profile on arrival. It is on the same
        // controller as the password and on none of its limits.
        for (var read = 1; read <= 15; read++)
        {
            foreach (string path in new[] { "/shifter/v1/account", "/shifter/v1/account/card", "/shifter/v1/auth/me" })
            {
                var answer = await client.GetAsync(path);

                Assert.True(answer.IsSuccessStatusCode, $"{path}, read {read}: {(int)answer.StatusCode}");
            }
        }
    }

    /// <summary>A session renews itself every quarter of an hour without anybody typing anything, and a client refused there signs its person out. So renewing is not one of the ten attempts, and somebody at the same address who has used all ten has not taken it from anybody.</summary>
    [Fact]
    public async Task Renewing_a_session_is_not_counted_among_sign_in_attempts()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();
        var caller = From(host, address);
        string login = $"renew{Random.Shared.Next(100_000, 999_999)}";

        var registered = await caller.PostAsJsonAsync(
            "/shifter/v1/auth/user/register",
            new { login, password = Password, first_name = "Тест", last_name = "Тестов" });

        Assert.True(registered.IsSuccessStatusCode, await registered.Content.ReadAsStringAsync());

        string? refresh = (await registered.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refresh_token").GetString();

        // The address spends everything it has at the door.
        var refused = false;

        for (var attempt = 1; attempt <= 12 && !refused; attempt++)
            refused = (await KnockAsync(caller, Nobody())).StatusCode == HttpStatusCode.TooManyRequests;

        Assert.True(refused, "the address was never refused, so the rest proves nothing");

        for (var round = 1; round <= 12; round++)
        {
            var renewed = await caller.PostAsJsonAsync("/shifter/v1/auth/refresh", new { refresh_token = refresh });

            Assert.True(renewed.IsSuccessStatusCode, $"renewal {round} answered {(int)renewed.StatusCode}");

            refresh = (await renewed.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("refresh_token").GetString();
        }

        // Nor is what the sign-in page asks before anybody has typed anything,
        // or signing out.
        Assert.Equal(HttpStatusCode.OK, (await caller.GetAsync("/shifter/v1/auth/google/config")).StatusCode);

        var left = await caller.PostAsJsonAsync("/shifter/v1/auth/logout", new { refresh_token = refresh });

        Assert.NotEqual(HttpStatusCode.TooManyRequests, left.StatusCode);
    }

    // ==== The general limit ====

    [Fact]
    public async Task The_general_limit_stands_beside_a_stricter_one()
    {
        await using var host = api.WithShippedLimits(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "3");
            builder.UseSetting("RateLimits:ApiPerPeriod", "1");
        });

        var caller = From(host, Api.SomeAddress());
        var answers = new List<HttpStatusCode>();

        for (var attempt = 1; attempt <= 4; attempt++) answers.Add((await KnockAsync(caller, Nobody())).StatusCode);

        // Three of the ten sign-in attempts used, and refused all the same:
        // a route with a limit of its own still answers to the general one.
        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests],
            answers);
    }

    [Fact]
    public async Task The_general_limit_is_counted_per_account_for_whoever_is_signed_in()
    {
        await using var host = api.WithShippedLimits(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "5");
            builder.UseSetting("RateLimits:ApiPerPeriod", "1");
        });

        string address = Api.SomeAddress();
        var (busy, _) = await api.SignInAsync("limit-busy", host, address);
        var answers = new List<HttpStatusCode>();

        for (var request = 1; request <= 6; request++)
            answers.Add((await busy.GetAsync("/shifter/v1/shifts")).StatusCode);

        Assert.Equal(5, answers.Count(status => status == HttpStatusCode.OK));

        var last = await busy.GetAsync("/shifter/v1/shifts");

        Assert.Equal(HttpStatusCode.TooManyRequests, last.StatusCode);
        Assert.True(last.Headers.RetryAfter?.Delta >= TimeSpan.FromSeconds(1));

        // Somebody else behind the same address has a count of their own.
        var (quiet, _) = await api.SignInAsync("limit-quiet", host, Api.SomeAddress());

        quiet.DefaultRequestHeaders.Remove("X-Forwarded-For");
        quiet.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        Assert.Equal(HttpStatusCode.OK, (await quiet.GetAsync("/shifter/v1/shifts")).StatusCode);
    }

    /// <summary>The health check is asked every few seconds by something with no token, and a page is a file. Neither is a controller and neither is counted.</summary>
    [Fact]
    public async Task What_no_controller_answers_is_not_counted()
    {
        await using var host = api.WithShippedLimits(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "2");
            builder.UseSetting("RateLimits:ApiPerPeriod", "1");
        });

        var caller = From(host, Api.SomeAddress());

        for (var check = 1; check <= 8; check++)
        {
            Assert.Equal(HttpStatusCode.OK, (await caller.GetAsync("/health")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await caller.GetAsync("/some-page")).StatusCode);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await caller.GetAsync("/shifter/v1/no-such-route")).StatusCode);
        }
    }

    /// <summary>The board's pictures come out of a bucket of their own: a full board of them spends nothing of the API's, and the API's being spent refuses no picture.</summary>
    [Fact]
    public async Task Photos_of_the_board_are_counted_apart_from_the_api()
    {
        await using var host = api.WithShippedLimits(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "2");
            builder.UseSetting("RateLimits:ApiPerPeriod", "1");
            builder.UseSetting("RateLimits:PhotoBurst", "6");
            builder.UseSetting("RateLimits:PhotoPerPeriod", "1");
        });

        string address = Api.SomeAddress();
        var stranger = From(host, address);
        string photo = $"/shifter/v1/gigs/photos/{new string('0', 32)}";

        // The API's two spent, and pictures still answered.
        for (var request = 1; request <= 3; request++) await stranger.GetAsync("/shifter/v1/gigs/mine");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await stranger.GetAsync("/shifter/v1/gigs/mine")).StatusCode);

        for (var picture = 1; picture <= 6; picture++)
            Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(photo)).StatusCode);

        // Past its own bucket a picture is refused like anything else.
        var refused = await stranger.GetAsync(photo);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);

        var body = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal("rate.limited", body.GetProperty("code").GetString());

        // Counted by address: another one starts with a full bucket.
        Assert.Equal(HttpStatusCode.NotFound, (await From(host, Api.SomeAddress()).GetAsync(photo)).StatusCode);
    }

    // ==== The assistant ====

    [Fact]
    public async Task The_forty_first_question_in_an_hour_is_refused_and_what_asks_no_model_still_answers()
    {
        await using var host = api.WithShippedLimits();

        var (client, _) = await api.SignInAsync("limit-ask", host, Api.SomeAddress());

        Task<HttpResponseMessage> AskAsync() =>
            client.PostAsJsonAsync("/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" });

        for (var question = 1; question <= 40; question++)
        {
            var answer = await AskAsync();

            Assert.True(answer.IsSuccessStatusCode, $"question {question} answered {(int)answer.StatusCode}");
        }

        await AssertRefusedAsync(await AskAsync(), Hour, "the forty-first question");

        // The written report is the same model and the same count.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        await AssertRefusedAsync(
            await client.GetAsync($"/shifter/v1/assistant/report?from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}"),
            Hour,
            "the report");

        // None of these asks a model anything, so none of them is refused: a
        // calendar reads the first three on every visit.
        string[] free =
        [
            $"/shifter/v1/brief/today?date={today:yyyy-MM-dd}&lang=ru",
            $"/shifter/v1/brief/blocks?date={today:yyyy-MM-dd}&lang=ru",
            $"/shifter/v1/brief/facts?date={today:yyyy-MM-dd}",
            "/shifter/v1/papers/chronicle",
            $"/shifter/v1/papers/accountant.csv?from={today.AddDays(-30):yyyy-MM-dd}&to={today:yyyy-MM-dd}",
            "/shifter/v1/assistant/messages",
            $"/shifter/v1/assistant/gaps?today={today:yyyy-MM-dd}",
        ];

        for (var visit = 1; visit <= 3; visit++)
        {
            foreach (string path in free)
            {
                var answer = await client.GetAsync(path);

                Assert.True(
                    answer.StatusCode != HttpStatusCode.TooManyRequests,
                    $"{path} was refused on visit {visit}");
            }
        }

        using var sheet = new MultipartFormDataContent
        {
            { new StringContent("date,hours,earned\n2026-11-02,8,900\n"), "file", "shifts.csv" },
        };

        var preview = await client.PostAsync("/shifter/v1/import/csv/preview", sheet);

        Assert.NotEqual(HttpStatusCode.TooManyRequests, preview.StatusCode);

        // And one account's hour is its own.
        var (other, _) = await api.SignInAsync("limit-ask2", host, Api.SomeAddress());

        Assert.True((await other.PostAsJsonAsync(
            "/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" })).IsSuccessStatusCode);
    }

    /// <summary>The count that matters is of calls to the model, wherever they start. A brief is one when it has to be written afresh; a question is always one.</summary>
    [Fact]
    public async Task The_model_is_asked_no_more_than_forty_times_an_hour_for_one_account_however_it_is_reached()
    {
        var model = new Model();

        await using var host = WithModel(model);

        var (client, _) = await api.SignInAsync("limit-model", host, Api.SomeAddress());

        // The model is asked only for an account that agreed to it.
        await AgreeAsync(client);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        async Task<string?> BriefAsync(DateOnly date, string lang)
        {
            var answer = await client.GetAsync($"/shifter/v1/brief/today?date={date:yyyy-MM-dd}&lang={lang}");

            Assert.True(answer.IsSuccessStatusCode, $"{date} {lang}: {(int)answer.StatusCode}");

            return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString();
        }

        // Today and tomorrow: two briefs nobody has written yet. (Tomorrow
        // rather than yesterday, so that midnight passing in the middle of
        // this moves neither out of reach.) Answered in our own words, and
        // worded by the model behind the answer.
        Assert.Equal("local", await BriefAsync(today, "ru"));
        Assert.Equal("local", await BriefAsync(today.AddDays(1), "uk"));

        await api.BriefWordingsAsync(host.Services);

        Assert.Equal(2, model.Asked.Count);

        // Asked again, they are read back rather than written again.
        Assert.Equal("model", await BriefAsync(today, "ru"));
        Assert.Equal("model", await BriefAsync(today.AddDays(1), "uk"));

        Assert.Equal(2, model.Asked.Count);

        // Sixty other days, which is as many briefs as nobody has written:
        // each is answered, and in our own words.
        for (var away = 5; away < 35; away++)
        {
            Assert.Equal("local", await BriefAsync(today.AddDays(away), "ru"));
            Assert.Equal("local", await BriefAsync(today.AddDays(-away), "ru"));
        }

        Assert.Equal(2, model.Asked.Count);

        // Forty questions are allowed in the hour, and thirty-eight calls are
        // left in it.
        var sources = new List<string?>();

        for (var question = 1; question <= 40; question++)
        {
            var answer = await client.PostAsJsonAsync(
                "/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" });

            Assert.True(answer.IsSuccessStatusCode, $"question {question} answered {(int)answer.StatusCode}");

            sources.Add((await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString());
        }

        Assert.Equal(40, model.Asked.Count);
        Assert.Equal(38, sources.Count(source => source == "model"));

        // The two the model was not asked were answered all the same.
        Assert.Equal(2, sources.Count(source => source == "local"));

        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            (await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new { text = "И ещё?" })).StatusCode);

        // A brief whose month has moved is written again — in our own words
        // now, and without an error, because the hour of the model is spent.
        var template = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Смена",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "10:00",
            end_time = "18:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        });

        template.EnsureSuccessStatusCode();

        int shift = (await template.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        (await client.PutAsJsonAsync($"/shifter/v1/days/{today:yyyy-MM-dd}", new
        {
            shifts = new[] { new { shift_id = shift, worked = true } },
            sales = Array.Empty<object>(),
        })).EnsureSuccessStatusCode();

        Assert.Equal("local", await BriefAsync(today, "ru"));

        await api.BriefWordingsAsync(host.Services);

        Assert.Equal("local", await BriefAsync(today, "ru"));
        Assert.Equal(40, model.Asked.Count);

        // Somebody else's hour is whole.
        var (other, _) = await api.SignInAsync("limit-model2", host, Api.SomeAddress());

        // The model is asked only for an account that agreed to it.
        await AgreeAsync(other);

        async Task<string?> TheirsAsync() =>
            (await (await other.GetAsync($"/shifter/v1/brief/today?date={today:yyyy-MM-dd}&lang=ru"))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString();

        Assert.Equal("local", await TheirsAsync());

        await api.BriefWordingsAsync(host.Services);

        Assert.Equal("model", await TheirsAsync());
        Assert.Equal(41, model.Asked.Count);
    }

    /// <summary>What the model writes is paid for by the token, shown or not. Each request says how much it may write.</summary>
    [Fact]
    public async Task Every_request_to_the_model_names_the_most_it_may_write()
    {
        var model = new Model();

        await using var host = WithModel(model);

        var (client, _) = await api.SignInAsync("limit-length", host, Api.SomeAddress());

        // The model is asked only for an account that agreed to it.
        await AgreeAsync(client);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        (await client.GetAsync($"/shifter/v1/brief/today?date={today:yyyy-MM-dd}&lang=ru")).EnsureSuccessStatusCode();

        // The brief is worded behind its answer: let it be, so the calls are
        // counted in the order they were asked for.
        await api.BriefWordingsAsync(host.Services);

        (await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" }))
            .EnsureSuccessStatusCode();
        (await client.GetAsync(
            $"/shifter/v1/assistant/report?from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}"))
            .EnsureSuccessStatusCode();

        int[] ceilings = model.Asked
            .Select(asked => asked.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32())
            .ToArray();

        Assert.Equal(
            [GeminiBriefClient.Tokens, GeminiAssistantClient.AnswerTokens, GeminiAssistantClient.ReportTokens],
            ceilings);

        // A ceiling, which is to say a small number: the point is that an
        // answer cannot run to pages.
        Assert.All(ceilings, ceiling => Assert.InRange(ceiling, 100, 1_000));
    }

    /// <summary>Without the account's consent the model is not asked at all, and so nothing is taken from its hour either: the count starts with the first call made after the consent is given.</summary>
    [Fact]
    public async Task Without_consent_the_model_is_not_asked_and_its_hour_is_not_spent()
    {
        var model = new Model();

        await using var host = WithModel(model);

        var (client, _) = await api.SignInAsync("limit-unasked", host, Api.SomeAddress());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        async Task<string?> SourceAsync(HttpResponseMessage answer)
        {
            Assert.True(answer.IsSuccessStatusCode, $"{(int)answer.StatusCode}");

            return (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString();
        }

        Task<HttpResponseMessage> AskAsync() =>
            client.PostAsJsonAsync("/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" });

        Task<HttpResponseMessage> BriefAsync(DateOnly date) =>
            client.GetAsync($"/shifter/v1/brief/today?date={date:yyyy-MM-dd}&lang=ru");

        // Thirty-nine of the route's forty, each of which would have been a
        // call to the model with the consent given.
        Assert.Equal("local", await SourceAsync(await BriefAsync(today)));
        Assert.Equal("local", await SourceAsync(await client.GetAsync(
            $"/shifter/v1/assistant/report?from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}")));

        for (var question = 1; question <= 38; question++)
            Assert.Equal("local", await SourceAsync(await AskAsync()));

        Assert.Empty(model.Asked);

        // The consents themselves are under the general limit only.
        await AgreeAsync(client);

        // Had those been counted, the hour would be spent. All three of these
        // reach the model. (Tomorrow rather than yesterday, so
        // that midnight passing in the middle of this moves neither out of
        // reach.)
        Assert.Equal("model", await SourceAsync(await AskAsync()));
        Assert.Equal("local", await SourceAsync(await BriefAsync(today)));
        Assert.Equal("local", await SourceAsync(await BriefAsync(today.AddDays(1))));

        // The briefs are worded behind the answers, and read on the next visit.
        await api.BriefWordingsAsync(host.Services);

        Assert.Equal("model", await SourceAsync(await BriefAsync(today)));
        Assert.Equal("model", await SourceAsync(await BriefAsync(today.AddDays(1))));

        Assert.Equal(3, model.Asked.Count);
    }

    /// <summary>An answer the model stopped at its ceiling ends wherever the count ran out, a place's stand-in included, so it is not shown: ours is.</summary>
    [Fact]
    public async Task An_answer_stopped_at_the_ceiling_is_ours_instead()
    {
        var model = new Model { Finish = "MAX_TOKENS" };

        await using var host = WithModel(model);

        var (client, _) = await api.SignInAsync("limit-cut", host, Api.SomeAddress());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        await AgreeAsync(client);

        var answer = await client.PostAsJsonAsync("/shifter/v1/assistant/ask", new { text = "Сколько я заработал?" });
        var report = await client.GetAsync(
            $"/shifter/v1/assistant/report?from={today.AddDays(-7):yyyy-MM-dd}&to={today:yyyy-MM-dd}");

        Assert.Equal(2, model.Asked.Count);
        Assert.Equal("local", (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString());
        Assert.Equal("local", (await report.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("source").GetString());
    }

    // ==== Contacts, crash reports, screens ====

    [Fact]
    public async Task The_twenty_first_answer_to_an_advert_in_an_hour_is_refused()
    {
        await using var host = api.WithShippedLimits();

        var (client, _) = await api.SignInAsync("limit-contact", host, Api.SomeAddress());

        // An advert that is not there is refused by the handler, and counted
        // before it gets that far.
        Task<HttpResponseMessage> AnswerAsync(HttpClient who) =>
            who.PostAsJsonAsync("/shifter/v1/gigs/2000000000/respond", new { quiet = true });

        for (var attempt = 1; attempt <= 20; attempt++)
        {
            var answer = await AnswerAsync(client);

            Assert.True(
                answer.StatusCode != HttpStatusCode.TooManyRequests,
                $"attempt {attempt} was refused already");
        }

        await AssertRefusedAsync(await AnswerAsync(client), Hour, "the twenty-first answer");

        var (other, _) = await api.SignInAsync("limit-contact2", host, Api.SomeAddress());

        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await AnswerAsync(other)).StatusCode);
    }

    /// <summary>An account is made in one request, so the count per account is joined by one per address: several accounts from one address share sixty an hour between them.</summary>
    [Fact]
    public async Task Contacts_asked_for_from_one_address_are_counted_whatever_account_asks()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();

        Task<HttpResponseMessage> AskAsync(HttpClient who) =>
            who.GetAsync("/shifter/v1/gigs/seekers/2000000000/contact");

        for (var account = 1; account <= 3; account++)
        {
            var (client, _) = await api.SignInAsync($"lca{account}", host, address);

            for (var attempt = 1; attempt <= 20; attempt++)
            {
                Assert.True(
                    (await AskAsync(client)).StatusCode != HttpStatusCode.TooManyRequests,
                    $"account {account}, attempt {attempt} was refused already");
            }
        }

        var (fourth, _) = await api.SignInAsync("lca4", host, address);

        await AssertRefusedAsync(await AskAsync(fourth), Hour, "the sixty-first from one address");

        // Somebody at another address is not held to it.
        var (elsewhere, _) = await api.SignInAsync("lca5", host, Api.SomeAddress());

        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await AskAsync(elsewhere)).StatusCode);
    }

    [Fact]
    public async Task The_eleventh_crash_report_in_an_hour_from_one_address_is_refused()
    {
        await using var host = api.WithShippedLimits();

        var caller = From(host, Api.SomeAddress());

        Task<HttpResponseMessage> ReportAsync(HttpClient who) => who.PostAsJsonAsync(
            "/shifter/v1/status/client-error", new { message = "TypeError: x is undefined", path = "/dashboard", build = "t" });

        for (var report = 1; report <= 10; report++)
            Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(caller)).StatusCode);

        await AssertRefusedAsync(await ReportAsync(caller), Hour, "the eleventh report");

        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(From(host, Api.SomeAddress()))).StatusCode);
    }

    /// <summary>Every screen opened is reported, with no token, so the count is per address. It has a limit of its own so that moving about the application spends nothing else.</summary>
    [Fact]
    public async Task Opening_screens_has_a_count_of_its_own()
    {
        // The general limit lets an address through a hundred and twenty at a
        // time as well, and a loop gets there in the same breath. Raised
        // here, so that what refuses is the limit this is about.
        await using var host = api.WithShippedLimits(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "100000");
            builder.UseSetting("RateLimits:ApiPerPeriod", "100000");
        });

        string address = Api.SomeAddress();
        var browser = From(host, address);

        Task<HttpResponseMessage> SeenAsync() =>
            browser.PostAsJsonAsync("/shifter/v1/status/seen", new { screen = "stats" });

        for (var screen = 1; screen <= 120; screen++)
        {
            var answer = await SeenAsync();

            Assert.True(answer.StatusCode == HttpStatusCode.NoContent, $"screen {screen}: {(int)answer.StatusCode}");
        }

        await AssertRefusedAsync(await SeenAsync(), Hour, "the hundred and twenty-first screen");

        // The same address, and nothing else it does is any the worse for it.
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await browser.PostAsJsonAsync("/shifter/v1/status/client-error", new { message = "x", path = "/", build = "t" }))
                .StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await KnockAsync(browser, Nobody())).StatusCode);

        var (person, _) = await api.SignInAsync("limit-seen", host, Api.SomeAddress());

        person.DefaultRequestHeaders.Remove("X-Forwarded-For");
        person.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        Assert.NotEqual(
            HttpStatusCode.TooManyRequests,
            (await person.PostAsJsonAsync("/shifter/v1/gigs/2000000000/respond", new { quiet = true })).StatusCode);
    }

    // ==== The calendar link ====

    /// <summary>A calendar service fetches everybody's links from the same few addresses, so an address is a crowd and a link is one subscriber.</summary>
    [Fact]
    public async Task A_calendar_link_is_counted_by_the_link_and_not_by_who_fetches_it()
    {
        await using var host = api.WithShippedLimits();

        async Task<string> LinkAsync(string who)
        {
            var (owner, _) = await api.SignInAsync(who, host, Api.SomeAddress());
            var issued = await owner.PostAsync("/shifter/v1/feed", null);

            issued.EnsureSuccessStatusCode();

            return $"/feed/{(await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()}.ics";
        }

        string link = await LinkAsync("limit-feed");

        // Ten fetches, each from somewhere else.
        for (var fetch = 1; fetch <= 10; fetch++)
        {
            var calendar = await From(host, Api.SomeAddress()).GetAsync(link);

            Assert.True(calendar.StatusCode == HttpStatusCode.OK, $"fetch {fetch}: {(int)calendar.StatusCode}");
        }

        string busy = Api.SomeAddress();

        await AssertRefusedAsync(await From(host, busy).GetAsync(link), Minute, "the eleventh fetch of one link");

        // The address that was just refused fetches somebody else's link, as
        // a calendar service would the next subscriber's.
        string another = await LinkAsync("limit-feed2");

        Assert.Equal(HttpStatusCode.OK, (await From(host, busy).GetAsync(another)).StatusCode);

        // And many links from one address are many subscribers, not one
        // caller to be refused at the tenth.
        for (var subscriber = 1; subscriber <= 15; subscriber++)
        {
            var missing = await From(host, busy).GetAsync($"/feed/{Guid.NewGuid():N}.ics");

            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Something_too_short_to_be_a_calendar_link_is_counted_against_whoever_sent_it()
    {
        await using var host = api.WithShippedLimits();

        var caller = From(host, Api.SomeAddress());

        // A different one each time: were these counted as links, none would
        // ever be asked for twice.
        for (var attempt = 1; attempt <= 10; attempt++)
            Assert.Equal(HttpStatusCode.NotFound, (await caller.GetAsync($"/feed/short{attempt}.ics")).StatusCode);

        await AssertRefusedAsync(await caller.GetAsync("/feed/short11.ics"), Minute, "the eleventh");
    }

    // ==== Attaching an address ====

    /// <summary>An address another account holds is refused in so many words, so how often an account may try one is how many addresses it can ask about.</summary>
    [Fact]
    public async Task The_eleventh_address_tried_in_an_hour_is_refused()
    {
        await using var host = api.WithShippedLimits();

        var (client, login) = await api.SignInAsync("limit-email", host, Api.SomeAddress());

        Task<HttpResponseMessage> TryAsync(HttpClient who, int attempt) => who.PutAsJsonAsync(
            "/shifter/v1/account/avatar/email", new { email = $"{login}.{attempt}.{who.GetHashCode()}@example.test" });

        for (var attempt = 1; attempt <= 10; attempt++)
            Assert.Equal(HttpStatusCode.OK, (await TryAsync(client, attempt)).StatusCode);

        await AssertRefusedAsync(await TryAsync(client, 11), Hour, "the eleventh address");

        // Counted per account: somebody else's first is their first.
        var (other, _) = await api.SignInAsync("limit-email2", host, Api.SomeAddress());

        Assert.Equal(HttpStatusCode.OK, (await TryAsync(other, 1)).StatusCode);
    }

    [Fact]
    public async Task Addresses_tried_from_one_address_are_counted_whatever_account_tries_them()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();
        int tried = 0;

        Task<HttpResponseMessage> TryAsync(HttpClient who, string login) => who.PutAsJsonAsync(
            "/shifter/v1/account/avatar/email", new { email = $"{login}.{++tried}@example.test" });

        // Three accounts, each inside its own ten, thirty in all.
        for (var account = 0; account < 3; account++)
        {
            var (client, login) = await api.SignInAsync($"limit-mail{account}", host, address);

            for (var attempt = 1; attempt <= 10; attempt++)
                Assert.Equal(HttpStatusCode.OK, (await TryAsync(client, login)).StatusCode);
        }

        var (fourth, fourthLogin) = await api.SignInAsync("limit-mail3", host, address);

        await AssertRefusedAsync(await TryAsync(fourth, fourthLogin), Hour, "the thirty-first address from one address");
    }

    // ==== Joining a team ====

    [Fact]
    public async Task The_eleventh_invite_code_tried_in_an_hour_is_refused()
    {
        await using var host = api.WithShippedLimits();

        var (client, _) = await api.SignInAsync("limit-join", host, Api.SomeAddress());

        Task<HttpResponseMessage> TryAsync(HttpClient who, int attempt) => who.PostAsJsonAsync(
            "/shifter/v1/teams/join", new { invite_code = $"ZZZZ{attempt:D2}", display_name = (string?)null });

        for (var attempt = 1; attempt <= 10; attempt++)
            Assert.Equal(HttpStatusCode.NotFound, (await TryAsync(client, attempt)).StatusCode);

        await AssertRefusedAsync(await TryAsync(client, 11), Hour, "the eleventh code");

        // Everything else about teams is as it was.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/shifter/v1/teams")).StatusCode);

        var (other, _) = await api.SignInAsync("limit-join2", host, Api.SomeAddress());

        Assert.Equal(HttpStatusCode.NotFound, (await TryAsync(other, 1)).StatusCode);
    }

    [Fact]
    public async Task Wrong_invite_codes_from_one_address_are_counted_whatever_account_tries_them()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();

        Task<HttpResponseMessage> TryAsync(HttpClient who, int attempt) => who.PostAsJsonAsync(
            "/shifter/v1/teams/join", new { invite_code = $"XXXX{attempt:D2}", display_name = (string?)null });

        // Two accounts behind one address, five wrong codes each: ten in all,
        // and neither account anywhere near its own limit.
        for (var account = 1; account <= 2; account++)
        {
            var client = await FromAsync(host, $"ljf{account}", address);

            for (var attempt = 1; attempt <= 5; attempt++)
                Assert.Equal(HttpStatusCode.NotFound, (await TryAsync(client, attempt)).StatusCode);
        }

        var third = await FromAsync(host, "ljf3", address);

        await AssertRefusedAsync(await TryAsync(third, 1), Hour, "the eleventh wrong code from one address");

        // Somewhere else is somewhere else.
        var elsewhere = await FromAsync(host, "ljf4", Api.SomeAddress());

        Assert.Equal(HttpStatusCode.NotFound, (await TryAsync(elsewhere, 1)).StatusCode);
    }

    [Fact]
    public async Task A_crew_joining_together_from_one_address_does_not_run_up_the_count_of_wrong_codes()
    {
        await using var host = api.WithShippedLimits();

        string address = Api.SomeAddress();

        var owner = await FromAsync(host, "ljcrewo", Api.SomeAddress());

        var team = JsonDocument.Parse(await (await owner.PostAsJsonAsync(
            "/shifter/v1/teams", new { name = "Бар на углу" })).Content.ReadAsStringAsync()).RootElement;

        string code = team.GetProperty("invite_code").GetString()!;

        // Twelve people on the bar's wifi, each with the right code.
        for (var person = 1; person <= 12; person++)
        {
            var client = await FromAsync(host, $"ljcrew{person}", address);

            var joined = await client.PostAsJsonAsync(
                "/shifter/v1/teams/join", new { invite_code = code, display_name = $"Бармен {person}" });

            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        }

        // And a typo after all of them is a typo, not a refusal.
        var last = await FromAsync(host, "ljcrew13", address);

        Assert.Equal(HttpStatusCode.NotFound, (await last.PostAsJsonAsync(
            "/shifter/v1/teams/join", new { invite_code = "QQQQQQ", display_name = (string?)null })).StatusCode);
    }

    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Last_weeks_code_tried_by_a_crew_on_one_network_does_not_lock_out_this_weeks()
    {
        var clock = new Hands(new DateTime(2033, 7, 1, 9, 0, 0, DateTimeKind.Utc));

        await using var host = api.WithShippedLimits(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new Shifter.Application.Common.Time.AppClock(time: clock))));

        string address = Api.SomeAddress();

        var owner = await FromAsync(host, "ljoldo", Api.SomeAddress());

        var team = JsonDocument.Parse(await (await owner.PostAsJsonAsync(
            "/shifter/v1/teams", new { name = "Бар на углу" })).Content.ReadAsStringAsync()).RootElement;

        string stale = team.GetProperty("invite_code").GetString()!;

        clock.Now = clock.Now.AddDays(8);

        // Twelve tries of the code pinned in the chat a week ago, from the bar's wifi.
        for (var account = 1; account <= 2; account++)
        {
            var client = await FromAsync(host, $"ljold{account}", address);

            for (var attempt = 1; attempt <= 6; attempt++)
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(
                    "/shifter/v1/teams/join", new { invite_code = stale, display_name = (string?)null })).StatusCode);
            }
        }

        var renewed = JsonDocument.Parse(await (await owner.PostAsync(
            $"/shifter/v1/teams/{team.GetProperty("id").GetInt32()}/code", null)).Content.ReadAsStringAsync()).RootElement;

        var colleague = await FromAsync(host, "ljold3", address);

        Assert.Equal(HttpStatusCode.OK, (await colleague.PostAsJsonAsync(
            "/shifter/v1/teams/join",
            new { invite_code = renewed.GetProperty("invite_code").GetString(), display_name = (string?)null })).StatusCode);
    }

    /// <summary>An account signed in from an address of its own, then calling from the one given: on the shipped limits, registering and signing in from one address is itself limited.</summary>
    private async Task<HttpClient> FromAsync(WebApplicationFactory<Program> host, string who, string address)
    {
        var (client, _) = await api.SignInAsync(who, host, Api.SomeAddress());

        client.DefaultRequestHeaders.Remove("X-Forwarded-For");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        return client;
    }

    // ==== The model, played by this file ====

    private static async Task AgreeAsync(HttpClient client) =>
        (await client.PutAsJsonAsync("/shifter/v1/account/consents", new { model_wording = true }))
            .EnsureSuccessStatusCode();

    private WebApplicationFactory<Program> WithModel(Model model) => api.WithShippedLimits(builder =>
    {
        builder.UseSetting("Brief:ApiKey", "a-key-that-opens-nothing");

        // The client the two model callers are handed. With this in its place
        // nothing here leaves the process, whatever the key says.
        builder.ConfigureTestServices(services => services
            .AddHttpClient(string.Empty)
            .ConfigurePrimaryHttpMessageHandler(() => model));
    });

    /// <summary>Answers as the model does and keeps what it was asked.</summary>
    private sealed class Model : HttpMessageHandler
    {
        public ConcurrentQueue<JsonElement> Asked { get; } = new();

        /// <summary>Why the model says it stopped: where it meant to, or at the ceiling it was given.</summary>
        public string Finish { get; set; } = "STOP";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "generativelanguage.googleapis.com")
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            var asked = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))
                .RootElement.Clone();

            Asked.Enqueue(asked);

            // The brief asks for an object; the assistant for prose.
            string text = asked.GetProperty("generationConfig").TryGetProperty("responseMimeType", out _)
                ? """{"headline":"Сегодня смена","body":"Месяц идёт ровно.","tip":"Отметьте чаевые.","mood":"🙂"}"""
                : "Ответ модели.";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    candidates = new[]
                    {
                        new { content = new { parts = new[] { new { text } } }, finishReason = Finish },
                    },
                }),
            };
        }
    }
}
