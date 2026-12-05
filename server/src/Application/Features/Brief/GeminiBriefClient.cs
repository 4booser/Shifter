using System.Text.Json;

using Serilog;

using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Brief;

/// <summary>Asks Gemini to say our numbers like a person would.</summary>
public sealed class GeminiBriefClient
{
    private readonly GeminiClient _gemini;
    private readonly ModelBudget _budget;

    public GeminiBriefClient(GeminiClient gemini, ModelBudget budget)
    {
        _gemini = gemini;
        _budget = budget;
    }

    public bool Enabled => _gemini.Enabled;

    /// <summary>
    /// The shape the brief has to come back in. Asked of the model by schema rather than by the prompt alone: an
    /// answer that is not this object is no brief, and every such answer was a brief written locally instead.
    /// </summary>
    private static readonly object Shape = new
    {
        type = "OBJECT",
        properties = new
        {
            body = new { type = "STRING" },
            tip = new { type = "STRING" },
            mood = new { type = "STRING" },
        },
        required = new[] { "body", "tip", "mood" },
    };

    private static readonly GeminiCall Call = new("a brief", 0.7, Tokens, TimeSpan.FromSeconds(20), Shape);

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

        var answer = await _gemini.GenerateAsync(prompt, Call, ct);

        if (answer is null) return null;

        try
        {
            using var parsed = JsonDocument.Parse(answer.Text);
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
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            Log.Warning(exception, "A brief came back from the model in a shape it was not asked for");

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
