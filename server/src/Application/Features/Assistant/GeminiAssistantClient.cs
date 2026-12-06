using System.Text.Json;

using Shifter.Application.Common.Text;
using Shifter.Application.Features.Brief;

namespace Shifter.Application.Features.Assistant;

/// <summary>The model, on the same short leash as the brief's: our finished figures go in as text, prose comes back, and…</summary>
public sealed class GeminiAssistantClient
{
    private readonly GeminiClient _gemini;

    public GeminiAssistantClient(GeminiClient gemini) => _gemini = gemini;

    public bool Enabled => _gemini.Enabled;

    /// <summary>
    /// An answer to one question, or null to fall back. The question goes to
    /// the model word for word; the places in the facts go under stand-ins,
    /// and come back under their own names.
    /// </summary>
    public async Task<string?> AnswerAsync(
        int userId, string question, AssistantFacts facts, CancellationToken ct, string? lang = null)
    {
        if (!Enabled) return null;

        var say = Say.In(lang);

        var aliases = PlaceAliases.For(facts);
        var told = aliases.Hide(facts);

        return aliases.Restore(await AskAsync($"""
            Ты — спокойный помощник в приложении учёта смен для работников общепита.
            Ниже готовые факты за период и вопрос человека.

            Правила, без исключений:
            — НЕ считай ничего сам и не выводи новых чисел. Разрешено называть только те
              суммы, часы и проценты, которые есть в фактах.
            — Если в фактах нет ответа, так и скажи и предложи, что отметить в приложении.
            — {say.Of("По-русски", "Українською")}, на «вы», 2–4 коротких предложения, без восклицаний и без пафоса.
            — Никаких советов про инвестиции, налоговое планирование или смену работы.
            {PlaceRule}

            ФАКТЫ:
            {Facts(told)}

            ВОПРОС: {question}

            Для ориентира — вот как на этот вопрос отвечает наш собственный счётчик,
            его цифры верны: {AssistantWriter.Answer(question, told, lang: lang)}
            """, 900, new GeminiCall("an assistant answer", 0.6, AnswerTokens, TimeSpan.FromSeconds(25)), userId, ct));
    }

    /// <summary>The report's prose, or null to fall back.</summary>
    public async Task<string?> ReportAsync(int userId, AssistantFacts facts, CancellationToken ct, string? lang = null)
    {
        if (!Enabled) return null;

        var say = Say.In(lang);

        var aliases = PlaceAliases.For(facts);
        var told = aliases.Hide(facts);

        return aliases.Restore(await AskAsync($"""
            Ты — спокойный помощник в приложении учёта смен для работников общепита.
            Напиши короткий разбор периода по готовым фактам.

            Правила, без исключений:
            — НЕ считай ничего сам. Только те числа, что есть в фактах.
            — 3–5 абзацев по 1–2 предложения, разделённых пустой строкой.
            — {say.Of("По-русски", "Українською")}, на «вы», спокойно и по делу, без восклицаний.
            — Последний абзац — одно практическое наблюдение о том, что стоит отметить
              или на что посмотреть в приложении.
            {PlaceRule}

            ФАКТЫ:
            {Facts(told)}

            Для ориентира — наш собственный разбор тех же фактов, его цифры верны:
            {string.Join("\n\n", AssistantWriter.Report(told, lang: lang).Paragraphs)}
            """, 2_000, new GeminiCall("a period report", 0.6, ReportTokens, TimeSpan.FromSeconds(25)), userId, ct));
    }

    /// <summary>The model sees a stand-in where a place is named, and has to hand it back untouched for the real name to be put in.</summary>
    private const string PlaceRule =
        "— Места работы названы метками вида МЕСТО_1. Называя место, пишите метку в точности так: "
        + "без кавычек, без перевода и без склонения. Настоящее название мы подставим сами.";

    /// <summary>Written as plain letters, not as escapes: a stand-in has to read in the facts exactly as the rule above spells it.</summary>
    private static readonly JsonSerializerOptions Plain = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Facts(AssistantFacts facts) => JsonSerializer.Serialize(facts, Plain);

    /// <summary>The most the model may write for one answer, and for one report. What it writes is paid for by the token whether or not it is shown, so the length is set where it is written rather than cut afterwards. Each is a little over what the characters kept can hold, because the same count covers whatever the model thinks to itself first.</summary>
    public const int AnswerTokens = 500;
    public const int ReportTokens = 1_000;

    private async Task<string?> AskAsync(string prompt, int cap, GeminiCall call, int userId, CancellationToken ct)
    {
        // Counted by the client, from the same hour the brief draws on: one
        // account's hour of the model is one number, whichever screen spends it.
        var answer = await _gemini.GenerateAsync(userId, prompt, call, ct);

        // An answer stopped at the ceiling is not shown: it ends mid-word, and
        // it may end inside a stand-in, where МЕСТО_12 cut short reads as
        // МЕСТО_1 and would come back as another place's name. Ours goes out
        // in its place.
        if (answer is null || answer.CutShort) return null;

        return answer.Text.Length <= cap ? answer.Text : answer.Text[..cap];
    }
}
