using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Shifter.Application.Features.Assistant;
using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// Every request to the model is put together in one place: the key in a header and never in the address, a ceiling
/// on what may be written, the shape a brief has to come back in, and a version of the model that does not move
/// under the app.
/// </summary>
public class GeminiClientTests
{
    private const string Key = "the-key";

    [Fact]
    public async Task The_key_goes_in_a_header_and_the_address_carries_no_key()
    {
        var model = new Model("""{"body":"Месяц идёт ровно.","tip":"Берегите силы.","mood":"🙂"}""");
        var brief = new GeminiBriefClient(Client(model), new ModelBudget(Options.Create(new BriefOptions())));

        var written = await brief.WriteAsync(1, Facts(), CancellationToken.None, "ru");

        Assert.NotNull(written);

        var seen = Assert.Single(model.Seen);

        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent",
            seen.Url.ToString());
        Assert.DoesNotContain("key=", seen.Url.Query);
        Assert.Equal(Key, seen.Key);

        // The brief comes back as an object of three strings, asked for by schema, within its ceiling.
        using var sent = JsonDocument.Parse(seen.Body);
        var config = sent.RootElement.GetProperty("generationConfig");

        Assert.Equal(GeminiBriefClient.Tokens, config.GetProperty("maxOutputTokens").GetInt32());
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        Assert.Equal(
            ["body", "tip", "mood"],
            config.GetProperty("responseSchema").GetProperty("required").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public async Task An_answer_and_a_report_each_go_out_with_their_own_ceiling()
    {
        var model = new Model("Месяц прошёл спокойно.");
        var assistant = new GeminiAssistantClient(Client(model), new ModelBudget(Options.Create(new BriefOptions())));

        await assistant.AnswerAsync(1, "как дела?", AssistantFacts(), CancellationToken.None);
        await assistant.ReportAsync(1, AssistantFacts(), CancellationToken.None);

        Assert.Equal(
            [GeminiAssistantClient.AnswerTokens, GeminiAssistantClient.ReportTokens],
            model.Seen.Select(seen => JsonDocument.Parse(seen.Body).RootElement
                .GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32()));
        Assert.All(model.Seen, seen => Assert.Equal(Key, seen.Key));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"code":404,"message":"models/gemini-3.5-flash-lite is not found for API version v1beta"}}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"Model gemini-3.5-flash-lite is not supported for generateContent"}}""")]
    public async Task A_model_taken_out_of_service_is_said_in_the_log_apart_from_everyday_refusals(HttpStatusCode status, string body)
    {
        var journal = new Journal();
        var gemini = Client(new Model(body, status), journal);

        Assert.Null(await gemini.GenerateAsync("?", new GeminiCall("a brief", 0.7, 100, TimeSpan.FromSeconds(5)), CancellationToken.None));

        var line = Assert.Single(journal.Lines);

        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Contains("gemini-3.5-flash-lite", line.Text);
        Assert.Contains("GEMINI_MODEL", line.Text);
    }

    [Fact]
    public async Task A_busy_model_is_an_everyday_refusal()
    {
        var journal = new Journal();
        var gemini = Client(new Model("{}", HttpStatusCode.TooManyRequests), journal);

        Assert.Null(await gemini.GenerateAsync("?", new GeminiCall("a brief", 0.7, 100, TimeSpan.FromSeconds(5)), CancellationToken.None));
        Assert.Equal(LogLevel.Warning, Assert.Single(journal.Lines).Level);
    }

    [Fact]
    public void The_model_is_a_version_and_not_an_alias_that_moves()
    {
        Assert.DoesNotContain("latest", new BriefOptions().Model);
    }

    // ==== The pieces ====

    private static GeminiClient Client(Model model, Journal? journal = null)
        => new(model, Options.Create(new BriefOptions { ApiKey = Key }), journal ?? new Journal());

    private static BriefFacts Facts() => new(
        "2026-11-20", "пятница", null, null, null, 1600m, 1, 4, null, null, 1600m, 1, 1600m, "2026-11-20", 0m, null, null, []);

    private static AssistantFacts AssistantFacts() => new(
        "2026-11-01", "2026-11-30", "ноябрь 2026", 1600m, 0m, 1600m, 0m, 1, 4, 400m, 1600m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m,
        0m, 0, 0, 1600m, "2026-11-20", "пятницу", null, 0m, 4m, 29, [], 0m, []);

    /// <summary>The model, which answers every prompt with the same text and keeps what it was sent.</summary>
    private sealed class Model(string text, HttpStatusCode status = HttpStatusCode.OK) : IHttpClientFactory
    {
        public sealed record Sent(Uri Url, string? Key, string Body);

        public List<Sent> Seen { get; } = [];

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Model model) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                model.Seen.Add(new Sent(
                    request.RequestUri!,
                    request.Headers.TryGetValues("x-goog-api-key", out var keys) ? keys.Single() : null,
                    await request.Content!.ReadAsStringAsync(ct)));

                var body = model.Status == HttpStatusCode.OK
                    ? JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = model.Text } } } } } })
                    : model.Text;

                return new HttpResponseMessage(model.Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
        }

        public string Text => text;

        public HttpStatusCode Status => status;
    }

    private sealed class Journal : ILogger<GeminiClient>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add((logLevel, formatter(state, exception)));
    }
}
