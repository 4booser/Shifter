namespace Shifter.Application.Features.Brief;

/// <summary>The daily brief's model.</summary>
public sealed class BriefOptions
{
    public const string Section = "Brief";

    /// <summary>Gemini API key. Empty means briefs are composed locally.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>The cheapest line that can hold a sentence together.</summary>
    public string Model { get; set; } = "gemini-flash-lite-latest";

    /// <summary>How many times an hour the model is asked on behalf of one account, across the brief and the assistant together. Past that the words are our own until the hour is over.</summary>
    public int HourlyPerAccount { get; set; } = 40;

    /// <summary>How many times a day the model is asked at all. A ceiling on the bill rather than on anybody's use: an ordinary day comes nowhere near it.</summary>
    public int DailyForEverybody { get; set; } = 10_000;
}
