using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The files that let the installed app open an invite link, served the way each phone reads them.</summary>
[Collection("api")]
public sealed class AppLinksOverHttpTests(Api api)
{
    private const string Fingerprint =
        "14:6D:E9:83:C5:73:06:50:D8:EE:B9:95:2F:34:FC:64:16:A0:83:42:E6:1D:BE:A8:8A:04:96:B2:3F:CF:44:E5";

    [Theory]
    [InlineData("shifter.ink")]
    [InlineData("www.shifter.ink")]
    public async Task The_apple_file_is_json_for_the_app_and_claims_only_the_invite_page(string site)
    {
        var client = api.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri($"http://{site}") });

        var response = await client.GetAsync("/.well-known/apple-app-site-association");

        // iOS follows no redirect here and takes nothing but JSON.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var details = Assert.Single(JsonDocument.Parse(await response.Content.ReadAsStringAsync())
            .RootElement.GetProperty("applinks").GetProperty("details").EnumerateArray());

        Assert.Equal("47J8FSUUL3.ink.shifter.app", Assert.Single(details.GetProperty("appIDs").EnumerateArray()).GetString());

        // The shared shift, the roster and the password reset stay with the browser.
        var paths = details.GetProperty("components").EnumerateArray()
            .Select(component => component.GetProperty("/").GetString())
            .ToArray();

        Assert.Equal(["/join*"], paths);
    }

    [Fact]
    public async Task The_apple_file_is_not_there_when_no_app_is_named()
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting("AppLinks:AppleAppIds", ""));

        var response = await host.CreateClient().GetAsync("/.well-known/apple-app-site-association");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_android_file_is_not_there_until_the_signing_key_is_named()
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting("AppLinks:AndroidFingerprints", ""));

        var response = await host.CreateClient().GetAsync("/.well-known/assetlinks.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        // And not the app's page in its place: a phone reading this wants JSON or nothing.
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("shifter.ink")]
    [InlineData("www.shifter.ink")]
    public async Task The_android_file_names_the_package_and_the_key_it_is_signed_with(string site)
    {
        using var host = api.WithWebHostBuilder(builder => builder.UseSetting("AppLinks:AndroidFingerprints", Fingerprint));

        var client = host.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri($"http://{site}") });
        var response = await client.GetAsync("/.well-known/assetlinks.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var statement = Assert.Single(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray());
        var target = statement.GetProperty("target");

        Assert.Equal("delegate_permission/common.handle_all_urls", Assert.Single(statement.GetProperty("relation").EnumerateArray()).GetString());
        Assert.Equal("android_app", target.GetProperty("namespace").GetString());
        Assert.Equal("ink.shifter.app", target.GetProperty("package_name").GetString());
        Assert.Equal(Fingerprint, Assert.Single(target.GetProperty("sha256_cert_fingerprints").EnumerateArray()).GetString());
    }
}
