using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shifter.Application.Features.Brief;

/// <summary>How one kind of question is put to the model.</summary>
/// <param name="Purpose">What the text is for, as the log names it: "a brief", "an assistant answer".</param>
/// <param name="Temperature">How freely the model may word it.</param>
/// <param name="MaxOutputTokens">The most the model may write. What it writes is paid for by the token whether or not it is shown, so the length is set where it is written rather than cut afterwards.</param>
/// <param name="Timeout">How long the answer is waited for before our own words go out instead.</param>
/// <param name="ResponseSchema">The shape a JSON answer must take, in the API's own schema, or null for prose.</param>
public sealed record GeminiCall(
    string Purpose,
    double Temperature,
    int MaxOutputTokens,
    TimeSpan Timeout,
    object? ResponseSchema = null);

/// <summary>What the model wrote, and whether it stopped there because it ran into <see cref="GeminiCall.MaxOutputTokens"/>.</summary>
public sealed record GeminiText(string Text, bool CutShort);

/// <summary>
/// The one place a request to Gemini is put together and sent. The brief and the assistant ask through it, and differ
/// only in what they ask and how they read the answer.
/// </summary>
/// <remarks>
/// <para>
/// The account's call is taken from <see cref="ModelBudget"/> here, at the one place a call is made, so that no route
/// to the model is a way around the count; and given back here when no answer came of it, since only an answer is
/// paid for. A call the person walked away from is kept: it was made.
/// </para>
/// <para>
/// The key goes in the <c>x-goog-api-key</c> header, never in the address. An address is what ends up in traces,
/// proxy logs and exception messages, and whether a key in its query is kept out of them depends on settings nobody
/// is looking at.
/// </para>
/// </remarks>
public sealed class GeminiClient
{
    private const string Endpoint = "https://generativelanguage.googleapis.com/v1beta/models";

    private readonly IHttpClientFactory _http;
    private readonly BriefOptions _options;
    private readonly ModelBudget _budget;
    private readonly ILogger<GeminiClient> _logger;

    public GeminiClient(
        IHttpClientFactory http, IOptions<BriefOptions> options, ModelBudget budget, ILogger<GeminiClient> logger)
    {
        _http = http;
        _options = options.Value;
        _budget = budget;
        _logger = logger;
    }

    public bool Enabled => !string.IsNullOrWhiteSpace(_options.ApiKey);

    /// <summary>The model's text, or null where there is none to use: no key, the account's calls spent, a refusal, no answer in time, an empty one.</summary>
    public async Task<GeminiText?> GenerateAsync(int userId, string prompt, GeminiCall call, CancellationToken ct)
    {
        if (!Enabled) return null;

        if (!_budget.TryTake(userId, out var taking)) return null;

        // Set once the model has answered: from there on the call is paid
        // for, whatever comes of reading it.
        var answered = false;

        try
        {
            using var client = _http.CreateClient();

            client.Timeout = call.Timeout;

            var generation = new Dictionary<string, object>
            {
                ["temperature"] = call.Temperature,
                ["maxOutputTokens"] = call.MaxOutputTokens,
            };

            if (call.ResponseSchema is not null)
            {
                generation["responseMimeType"] = "application/json";
                generation["responseSchema"] = call.ResponseSchema;
            }

            var payload = new
            {
                contents = new[] { new { parts = new[] { new { text = prompt } } } },
                generationConfig = generation,
            };

            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{Endpoint}/{Uri.EscapeDataString(_options.Model)}:generateContent");

            request.Headers.Add("x-goog-api-key", _options.ApiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                Refused(call, response.StatusCode, body);
                _budget.GiveBack(taking);

                return null;
            }

            answered = true;

            using var document = JsonDocument.Parse(body);
            var candidate = document.RootElement.GetProperty("candidates")[0];

            var cutShort = candidate.TryGetProperty("finishReason", out var reason)
                && reason.GetString() == "MAX_TOKENS";

            // Said in the log, because a ceiling set too low shows up nowhere
            // else: the words are quietly ours instead of the model's.
            if (cutShort)
                _logger.LogWarning("Gemini stopped {Purpose} at the ceiling of {Tokens} tokens", call.Purpose, call.MaxOutputTokens);

            var text = candidate
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            return string.IsNullOrWhiteSpace(text) ? null : new GeminiText(text.Trim(), cutShort);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Gemini could not be asked for {Purpose}", call.Purpose);

            if (!answered) _budget.GiveBack(taking);

            return null;
        }
    }

    /// <summary>
    /// A refusal, logged. A model taken out of service answers 404, or 400 naming the model, on every request from
    /// then on, and the app goes on working on its own words: that is said loudly and apart from the everyday
    /// refusals, or a version retired by Google would turn into a quiet, permanent fallback nobody notices.
    /// </summary>
    private void Refused(GeminiCall call, HttpStatusCode status, string body)
    {
        var gone = status == HttpStatusCode.NotFound
            || (status == HttpStatusCode.BadRequest
                && body.Contains("model", StringComparison.OrdinalIgnoreCase)
                && (body.Contains("not found", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("not supported", StringComparison.OrdinalIgnoreCase)));

        if (gone)
        {
            _logger.LogError(
                "Gemini does not know the model {Model} any more ({Status}): every brief and answer is our own until Brief__Model (GEMINI_MODEL) names a model it serves",
                _options.Model,
                (int)status);

            return;
        }

        _logger.LogWarning("Gemini refused {Purpose}: {Status}", call.Purpose, (int)status);
    }
}
