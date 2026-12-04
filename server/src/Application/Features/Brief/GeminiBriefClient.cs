using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Options;

using Serilog;

using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Brief;

/// <summary>Asks Gemini to say our numbers like a person would.</summary>
public sealed class GeminiBriefClient
{
    private readonly IHttpClientFactory _http;
    private readonly BriefOptions _options;
    private readonly ModelBudget _budget;

    public GeminiBriefClient(IHttpClientFactory http, IOptions<BriefOptions> options, ModelBudget budget)
    {
        _http = http;
        _options = options.Value;
        _budget = budget;
    }

    public bool Enabled => !string.IsNullOrWhiteSpace(_options.ApiKey);

    /// <summary>The most the model may write for one brief. The three fields at their longest come to well under this; the room above them is for whatever the model thinks to itself first, which is counted in the same number, and an object cut short of its closing brace is no brief at all.</summary>
    public const int Tokens = 400;

    /// <summary>
    /// The paragraph, the tip and the mood, or null to fall back. The headline
    /// is not asked for: it names today's shift, and that name stays here.
    /// </summary>
    public async Task<(string Body, string Tip, string Mood)?> WriteAsync(
        int userId,
        BriefFacts facts,
        CancellationToken ct,
        string? lang = null)
    {
        var say = Say.In(lang);

        if (!Enabled) return null;

        // Asked for here, at the one place a call is made, so that no route
        // to this method is a way around the count.
        if (!_budget.TryTake(userId)) return null;

        var prompt = $"""
            Ты — спокойный помощник в приложении учёта смен для работников общепита.
            Ниже готовые факты. НЕ считай ничего сам, не выдумывай цифр и не добавляй тех,
            которых нет. Ответь строго JSON-объектом с полями body, tip, mood.

            body — 2–3 коротких предложения про месяц и темп (до 240 знаков).
            tip — один конкретный совет или пожелание на смену (до 120 знаков).
            mood — один эмодзи.

            {say.Of("Пиши по-русски", "Пиши українською")}, на «вы», без восклицаний и без пафоса.

            ФАКТЫ:
            {JsonSerializer.Serialize(Told(facts, lang), new JsonSerializerOptions { WriteIndented = true })}
            """;

        try
        {
            using var client = _http.CreateClient();

            client.Timeout = TimeSpan.FromSeconds(20);

            var url =
                $"https://generativelanguage.googleapis.com/v1beta/models/{_options.Model}:generateContent?key={_options.ApiKey}";
            var payload = new
            {
                contents = new[] { new { parts = new[] { new { text = prompt } } } },
                generationConfig = new
                {
                    temperature = 0.7,
                    responseMimeType = "application/json",
                    maxOutputTokens = Tokens,
                },
            };

            using var response = await client.PostAsync(
                url,
                new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
                ct);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Gemini refused a brief: {Status}", (int)response.StatusCode);

                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var candidate = document.RootElement.GetProperty("candidates")[0];

            // Said in the log, because a ceiling set too low shows up nowhere
            // else: the brief is quietly ours instead of the model's.
            if (candidate.TryGetProperty("finishReason", out var reason)
                && reason.GetString() == "MAX_TOKENS")
            {
                Log.Warning("Gemini stopped a brief at the ceiling of {Tokens} tokens", Tokens);
            }

            var text = candidate
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (string.IsNullOrWhiteSpace(text)) return null;

            using var parsed = JsonDocument.Parse(text);
            var root = parsed.RootElement;

            string? Read(string name)
                => root.TryGetProperty(name, out var value) ? value.GetString() : null;

            var body = Read("body");

            // A brief without its load-bearing paragraph is not a brief.
            if (string.IsNullOrWhiteSpace(body)) return null;

            return (
                Clip(body, 320),
                Clip(Read("tip") ?? "", 160),
                Clip(Read("mood") ?? "💡", 4));
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "A brief could not be written by the model");

            return null;
        }
    }

    /// <summary>
    /// What the model is told. A shift is named by the person who made it, very
    /// often after the venue, and wording a month does not need that name: the
    /// model learns that there is a shift today and when, and nothing of what
    /// it is called. The stand-in is a plain word in the reader's language,
    /// because a model copies a name as it finds it.
    /// </summary>
    public static BriefFacts Told(BriefFacts facts, string? lang = null)
        => facts with { ShiftName = facts.ShiftName is null ? null : Say.In(lang).Of("смена", "зміна") };

    private static string Clip(string value, int max)
    {
        var trimmed = value.Trim();

        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}
