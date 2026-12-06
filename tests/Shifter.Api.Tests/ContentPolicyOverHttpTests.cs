using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

using Shifter.Api.Extensions;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The content policy every page goes out with.</summary>
[Collection("api")]
public sealed class ContentPolicyOverHttpTests(Api api) : IDisposable
{
    private const string Strict =
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self'; "
        + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>A stand-in for the exported app: two pages, each with an inline script of its own.</summary>
    private readonly string _site = Directory.CreateTempSubdirectory("shifter-site-").FullName;

    public void Dispose() => Directory.Delete(_site, recursive: true);

    private WebApplicationFactory<Program> Site(bool? enforce = null)
    {
        File.WriteAllText(Path.Combine(_site, "index.html"), "<html><head><script>window.index=1</script></head></html>");
        File.WriteAllText(Path.Combine(_site, "login.html"), "<html><head><script>window.login=1</script></head></html>");
        File.WriteAllText(Path.Combine(_site, "404.html"), "<html><head><script>window.missing=1</script></head></html>");

        return api.WithWebHostBuilder(builder =>
        {
            // The files themselves come from here whatever web root the host
            // settled on: a real export beside the server would otherwise win.
            builder.ConfigureTestServices(services => services.Configure<StaticFileOptions>(
                options => options.FileProvider = new PhysicalFileProvider(_site)));

            // And the rewrite that finds a page's file by its address looks in
            // the web root, so that is here too.
            builder.UseWebRoot(_site);

            if (enforce is bool on) builder.UseSetting(ContentPolicy.EnforceSetting, on ? "true" : "false");
        });
    }

    /// <summary>The smallest JPEG there is; a listing will not go up without three photos.</summary>
    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private static string Only(HttpResponseMessage response, string header)
        => Assert.Single(response.Headers.GetValues(header));

    private static string Hash(string script)
        => Assert.Single(ContentPolicy.InlineScriptHashes($"<script>{script}</script>"));

    [Fact]
    public async Task A_page_of_the_app_reports_against_the_hashes_of_its_own_scripts()
    {
        using var site = Site();
        var client = site.CreateClient();

        var login = await client.GetAsync("/login.html", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False(login.Headers.Contains(ContentPolicy.Header));

        string policy = Only(login, ContentPolicy.ReportOnlyHeader);

        Assert.Contains($"script-src 'self' '{Hash("window.login=1")}' https://accounts.google.com/gsi/client;", policy);
        Assert.DoesNotContain(Hash("window.index=1"), policy);
        Assert.Contains("report-uri /shifter/v1/status/csp", policy);
    }

    [Fact]
    public async Task An_address_with_no_page_is_answered_with_the_apps_404_and_its_hashes()
    {
        using var site = Site();
        var client = site.CreateClient();

        var deep = await client.GetAsync("/somewhere/nobody/built", TestContext.Current.CancellationToken);

        // Not the landing: index.html is built for «/» alone, and drawn at
        // another address it would be the wrong page under the wrong address.
        Assert.Equal(HttpStatusCode.NotFound, deep.StatusCode);
        Assert.Contains("window.missing=1", await deep.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains($"'{Hash("window.missing=1")}'", Only(deep, ContentPolicy.ReportOnlyHeader));
        Assert.DoesNotContain(Hash("window.index=1"), Only(deep, ContentPolicy.ReportOnlyHeader));
    }

    [Fact]
    public async Task The_404_page_by_its_own_name_says_404_too()
    {
        using var site = Site();
        var client = site.CreateClient();

        var named = await client.GetAsync("/404.html", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, named.StatusCode);
    }

    [Fact]
    public async Task A_page_of_the_app_is_found_with_a_slash_after_its_name()
    {
        using var site = Site();
        var client = site.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        var login = await client.GetAsync("/login/", ct);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains("window.login=1", await login.Content.ReadAsStringAsync(ct));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/", ct)).StatusCode);
    }

    [Fact]
    public async Task The_setting_turns_the_report_into_the_rule()
    {
        using var site = Site(enforce: true);
        var client = site.CreateClient();

        var login = await client.GetAsync("/login.html", TestContext.Current.CancellationToken);

        Assert.False(login.Headers.Contains(ContentPolicy.ReportOnlyHeader));
        Assert.Contains($"'{Hash("window.login=1")}'", Only(login, ContentPolicy.Header));
    }

    [Fact]
    public async Task The_letters_way_out_runs_nothing()
    {
        var client = api.CreateClient();

        var page = await client.GetAsync("/letters/stop?key=nobody", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(Strict, Only(page, ContentPolicy.Header));
    }

    [Fact]
    public async Task A_roster_at_its_link_runs_nothing_and_neither_does_a_dead_one()
    {
        var (client, _) = await api.SignInAsync("cspr");
        var ct = TestContext.Current.CancellationToken;

        var roster = await Json(await client.PostAsJsonAsync("/shifter/v1/rosters", new { title = "Бар" }, ct));
        int id = roster.GetProperty("id").GetInt32();
        var shared = await Json(await client.PostAsync($"/shifter/v1/rosters/{id}/share", null, ct));
        string slug = shared.GetProperty("share_slug").GetString()!;

        var page = await client.GetAsync($"/r/{slug}", ct);
        var gone = await client.GetAsync("/r/nothinghere1", ct);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(Strict, Only(page, ContentPolicy.Header));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(Strict, Only(gone, ContentPolicy.Header));
    }

    [Fact]
    public async Task A_shared_listing_and_a_work_card_run_nothing()
    {
        var (client, login) = await api.SignInAsync("cspg");
        var ct = TestContext.Current.CancellationToken;

        // A listing has a public page once its account has been around a week.
        await api.AgeAsync(login, 30);

        var gig = await Json(await client.PostAsJsonAsync(
            "/shifter/v1/gigs",
            new
            {
                venue = "Бар",
                category = "bartender",
                employment = "freelance",
                title = "Бармен",
                city = "Київ",
                date = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd"),
                start = "18:00",
                end = "23:00",
                pay_amount = 900,
                pay_period = "shift",
                slots = 1,
                photos = new[] { Pixel, Pixel, Pixel },
            },
            ct));
        var card = await Json(await client.PutAsJsonAsync(
            "/shifter/v1/account/card",
            new { on = true, show_places = true, show_money = false },
            ct));

        var listing = await client.GetAsync($"/g/{gig.GetProperty("share_slug").GetString()}", ct);
        var record = await client.GetAsync($"/c/{card.GetProperty("slug").GetString()}", ct);

        Assert.Equal(HttpStatusCode.OK, listing.StatusCode);
        Assert.Equal(Strict, Only(listing, ContentPolicy.Header));
        Assert.Equal(HttpStatusCode.OK, record.StatusCode);
        Assert.Equal(Strict, Only(record, ContentPolicy.Header));
    }

    [Theory]
    [InlineData("""{"csp-report":{"document-uri":"https://shifter.ink/login","effective-directive":"script-src-elem","blocked-uri":"inline"}}""")]
    [InlineData("not a report at all")]
    public async Task A_report_from_the_browser_is_taken_in_its_own_content_type(string body)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        using var content = new StringContent(body, Encoding.UTF8);
        content.Headers.ContentType = new("application/csp-report");

        var response = await client.PostAsync(ContentPolicy.ReportPath, content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
