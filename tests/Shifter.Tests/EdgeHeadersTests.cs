using System.Text.RegularExpressions;

using Xunit;

namespace Shifter.Tests;

/// <summary>The headers the proxy in front of production adds to every answer, read from docker/Caddyfile as it ships.</summary>
public class EdgeHeadersTests
{
    private static string Caddyfile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return File.ReadAllText(Path.Combine(directory!.FullName, "docker/Caddyfile"));
    }

    /// <summary>Each feature the Permissions-Policy names, with the origins it allows.</summary>
    private static Dictionary<string, string> PermissionsPolicy()
    {
        var headers = Regex.Matches(Caddyfile(), "^\\s*Permissions-Policy \"([^\"]*)\"", RegexOptions.Multiline);

        // One line, so there is no second one somewhere else to win over it.
        Assert.Single(headers);

        return headers[0].Groups[1].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1]);
    }

    [Fact]
    public void The_app_may_ask_where_the_person_is_on_its_own_pages()
    {
        // «I am here now» on a place of work and the offer to start a shift on
        // arrival both read the position. With geolocation=() Chromium refuses
        // the question before the person is ever asked.
        Assert.Equal("(self)", PermissionsPolicy()["geolocation"]);
    }

    [Fact]
    public void The_camera_the_microphone_and_payments_stay_off()
    {
        var policy = PermissionsPolicy();

        Assert.Equal("()", policy["camera"]);
        Assert.Equal("()", policy["microphone"]);
        Assert.Equal("()", policy["payment"]);
    }

    /// <summary>The paths the proxy marks no-cache, which overrides whatever the app says about keeping them.</summary>
    private static string[] RevalidatedExcept()
    {
        var entry = Regex.Matches(Caddyfile(), "^\\s*@entry not path (.+)$", RegexOptions.Multiline);

        Assert.Single(entry);
        Assert.Matches("^\\s*header @entry Cache-Control \"no-cache\"$", Caddyfile().Split('\n').First(line => line.Contains("header @entry")));

        return entry[0].Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void The_gig_photos_keep_the_caching_the_app_gives_them()
    {
        // A photo's address names one picture for good, and the app says so
        // with a year's immutable caching; no-cache from the proxy would win
        // and ask for every photo again whenever the board opens.
        var except = RevalidatedExcept();

        Assert.Contains("/shifter/v1/gigs/photos/*", except);
        Assert.Contains("/g/*/photo", except);
        Assert.Contains("/_next/*", except);
    }
}
