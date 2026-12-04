using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders.Physical;

using Shifter.Api.Extensions;
using Shifter.Application.Features.Diagnostics;

using Xunit;

namespace Shifter.Tests;

/// <summary>What the pages this server sends may run, and what a browser may tell it about that.</summary>
public class ContentPolicyTests
{
    /// <summary>The worked example from the CSP documentation, so the hash is checked against somebody else's arithmetic.</summary>
    private const string Hello = "alert('Hello, world.');";
    private const string HelloHash = "sha256-qznLcsROx4GACP2dm0UCKCzCG+HiZ1guq6ZZDob/Tng=";

    private static string ScriptSource(string policy)
        => policy.Split(';').Select(part => part.Trim()).Single(part => part.StartsWith("script-src ", StringComparison.Ordinal));

    [Fact]
    public void An_inline_script_is_allowed_by_the_hash_of_its_text()
    {
        Assert.Equal([HelloHash], ContentPolicy.InlineScriptHashes($"<head><script>{Hello}</script></head>"));
    }

    [Fact]
    public void Only_inline_scripts_with_something_in_them_are_hashed_and_each_once()
    {
        string html =
            "<script src=\"/_next/static/chunks/a.js\" async=\"\"></script>"
            + $"<script id=\"_R_\">{Hello}</script>"
            + "<script></script>"
            + $"<SCRIPT>{Hello}</SCRIPT>"
            + "<script>self.__next_f.push([1])</script>";

        var hashes = ContentPolicy.InlineScriptHashes(html);

        Assert.Equal(2, hashes.Count);
        Assert.Equal(HelloHash, hashes[0]);
        Assert.StartsWith("sha256-", hashes[1]);
    }

    [Fact]
    public void Line_breaks_are_hashed_as_the_browser_reads_them()
    {
        // The parser turns CRLF into LF before a script's text exists, so a
        // file saved with Windows line endings must hash the same.
        Assert.Equal(
            ContentPolicy.InlineScriptHashes("<script>a();\nb();</script>"),
            ContentPolicy.InlineScriptHashes("<script>a();\r\nb();</script>"));
    }

    [Fact]
    public void The_app_runs_its_own_files_its_own_hashes_and_googles_sign_in_and_nothing_inline_besides()
    {
        string script = ScriptSource(ContentPolicy.ForApp([HelloHash, "sha256-other"]));

        Assert.Equal(
            $"script-src 'self' '{HelloHash}' 'sha256-other' https://accounts.google.com/gsi/client",
            script);
        Assert.DoesNotContain("unsafe", script);
    }

    [Fact]
    public void The_app_cannot_be_framed_rebased_or_handed_a_plugin()
    {
        string policy = ContentPolicy.ForApp([]);

        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("base-uri 'none'", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.Contains($"report-uri {ContentPolicy.ReportPath}", policy);
    }

    [Fact]
    public void A_page_written_for_strangers_runs_nothing_at_all()
    {
        Assert.StartsWith("default-src 'none';", ContentPolicy.Scriptless);
        Assert.DoesNotContain("script-src", ContentPolicy.Scriptless);
        Assert.Contains("frame-ancestors 'none'", ContentPolicy.Scriptless);
    }

    [Fact]
    public void A_page_of_the_app_is_sent_with_the_hashes_of_its_own_scripts_reported_until_enforced()
    {
        string folder = Directory.CreateTempSubdirectory("shifter-csp-").FullName;

        try
        {
            string page = Path.Combine(folder, "login.html");
            File.WriteAllText(page, $"<html><head><script>{Hello}</script></head></html>");

            var reported = Serve(ContentPolicy.ForAppPages(enforce: false), page);

            Assert.False(reported.ContainsKey(ContentPolicy.Header));
            Assert.Contains($"'{HelloHash}'", reported[ContentPolicy.ReportOnlyHeader].ToString());

            var enforced = Serve(ContentPolicy.ForAppPages(enforce: true), page);

            Assert.False(enforced.ContainsKey(ContentPolicy.ReportOnlyHeader));
            Assert.Contains($"'{HelloHash}'", enforced[ContentPolicy.Header].ToString());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_rebuilt_page_is_read_again_rather_than_sent_with_the_old_hashes()
    {
        string folder = Directory.CreateTempSubdirectory("shifter-csp-").FullName;

        try
        {
            string page = Path.Combine(folder, "index.html");
            var prepare = ContentPolicy.ForAppPages(enforce: false);

            File.WriteAllText(page, "<script>first()</script>");
            File.SetLastWriteTimeUtc(page, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            string before = Serve(prepare, page)[ContentPolicy.ReportOnlyHeader].ToString();

            File.WriteAllText(page, "<script>second()</script>");
            File.SetLastWriteTimeUtc(page, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            string after = Serve(prepare, page)[ContentPolicy.ReportOnlyHeader].ToString();

            Assert.NotEqual(before, after);
            Assert.Equal(ContentPolicy.ForApp(ContentPolicy.InlineScriptHashes("<script>second()</script>")), after);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_file_that_is_not_a_page_gets_no_policy()
    {
        string folder = Directory.CreateTempSubdirectory("shifter-csp-").FullName;

        try
        {
            string script = Path.Combine(folder, "sw.js");
            File.WriteAllText(script, "self.addEventListener('fetch', () => {});");

            var headers = Serve(ContentPolicy.ForAppPages(enforce: true), script);

            Assert.False(headers.ContainsKey(ContentPolicy.Header));
            Assert.False(headers.ContainsKey(ContentPolicy.ReportOnlyHeader));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static IHeaderDictionary Serve(Action<StaticFileResponseContext> prepare, string path)
    {
        var context = new DefaultHttpContext();

        prepare(new StaticFileResponseContext(context, new PhysicalFileInfo(new FileInfo(path))));

        return context.Response.Headers;
    }

    [Fact]
    public void A_report_keeps_the_directive_the_origin_and_the_path()
    {
        var report = ContentPolicyReport.Read("""
            {"csp-report":{
              "document-uri":"https://shifter.ink/reset?token=abc123secret#top",
              "effective-directive":"script-src-elem",
              "violated-directive":"script-src-elem",
              "blocked-uri":"https://evil.example/x.js?session=steal",
              "original-policy":"default-src 'self'"}}
            """);

        Assert.Equal(("script-src-elem", "https://evil.example", "/reset"), report);
    }

    [Fact]
    public void An_inline_refusal_is_named_by_its_keyword()
    {
        var report = ContentPolicyReport.Read(
            """{"csp-report":{"document-uri":"https://shifter.ink/","violated-directive":"script-src 'self'","blocked-uri":"inline"}}""");

        Assert.Equal(("script-src", "inline", "/"), report);
    }

    [Fact]
    public void An_extension_is_named_by_its_scheme_so_it_reads_apart_from_the_sites_own_fault()
    {
        var report = ContentPolicyReport.Read(
            """{"csp-report":{"document-uri":"https://shifter.ink/dashboard","effective-directive":"script-src-elem","blocked-uri":"chrome-extension://abcdefghijklmnop/inject.js"}}""");

        Assert.Equal(("script-src-elem", "chrome-extension", "/dashboard"), report);
    }

    [Fact]
    public void An_address_is_written_down_as_scheme_host_and_port_only_and_never_at_length()
    {
        var withUser = ContentPolicyReport.Read(
            """{"csp-report":{"effective-directive":"connect-src","blocked-uri":"https://user:secret@cdn.example:8443/a"}}""");
        var longHost = ContentPolicyReport.Read(
            $$$"""{"csp-report":{"effective-directive":"connect-src","blocked-uri":"https://{{{new string('a', 60)}}}.{{{new string('b', 60)}}}.example/"}}""");

        Assert.Equal("https://cdn.example:8443", withUser?.Blocked);
        Assert.True(longHost?.Blocked.Length <= 100);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"message":"hello"}""")]
    [InlineData("""{"csp-report":{"effective-directive":"<b>script</b>","blocked-uri":"inline"}}""")]
    [InlineData("""{"csp-report":{"blocked-uri":"inline"}}""")]
    public void Anything_that_is_not_a_report_is_not_written_down(string body)
    {
        Assert.Null(ContentPolicyReport.Read(body));
    }

    [Fact]
    public void A_body_far_larger_than_a_report_is_not_read()
    {
        string padding = new('a', ContentPolicyReport.BodyMax);

        Assert.Null(ContentPolicyReport.Read(
            $$$"""{"csp-report":{"effective-directive":"img-src","blocked-uri":"data","x":"{{{padding}}}"}}"""));
    }
}
