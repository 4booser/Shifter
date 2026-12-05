namespace Shifter.Application.Features.Brief;

/// <summary>The daily brief's model.</summary>
public sealed class BriefOptions
{
    public const string Section = "Brief";

    /// <summary>Gemini API key. Empty means briefs are composed locally.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// The cheapest line that can hold a sentence together, named by its version. An alias such as
    /// <c>gemini-flash-lite-latest</c> is moved by Google to each new model as it comes out, and with it the wording,
    /// the quality and the price, without a deploy. A version stays what it was until it is retired, and its
    /// retirement is said loudly in the log (see <see cref="GeminiClient"/>). Production sets it through GEMINI_MODEL.
    /// </summary>
    public string Model { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>How many times an hour the model is asked on behalf of one account, across the brief and the assistant together. Past that the words are our own until the hour is over.</summary>
    public int HourlyPerAccount { get; set; } = 40;

    /// <summary>How many times a day the model is asked at all. A ceiling on the bill rather than on anybody's use: an ordinary day comes nowhere near it.</summary>
    public int DailyForEverybody { get; set; } = 10_000;
}
