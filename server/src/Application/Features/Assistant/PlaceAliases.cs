using System.Text.RegularExpressions;

namespace Shifter.Application.Features.Assistant;

/// <summary>
/// Stand-ins for the names of the places somebody works at, for the length of
/// one question to the model. A place is named by the person who added it,
/// usually after the employer, and wording an answer does not need that name:
/// the model is told «МЕСТО_1», and the real one is put back here before
/// anybody reads the answer.
/// </summary>
public sealed partial class PlaceAliases
{
    /// <summary>The bucket for shifts with no place set. Ours, not somebody's employer, so it goes as it is.</summary>
    public const string NoPlace = "без места";

    /// <summary>The same bucket in Ukrainian.</summary>
    public const string NoPlaceUk = "без місця";

    private const string Stem = "МЕСТО_";

    private readonly string[] _names;

    private PlaceAliases(string[] names) => _names = names;

    public static PlaceAliases For(AssistantFacts facts)
        => new(facts.Places
            .Select(place => place.Name)
            .Where(name => name is not (NoPlace or NoPlaceUk))
            .Distinct()
            .ToArray());

    /// <summary>The same facts with every place under its stand-in.</summary>
    public AssistantFacts Hide(AssistantFacts facts)
        => facts with
        {
            Places = facts.Places
                .Select(place => place with { Name = Alias(place.Name) })
                .ToArray(),
        };

    /// <summary>
    /// The model's words with the real names back in, or null where a stand-in
    /// came back in a shape that cannot be traced to a place: bent into another
    /// case, or numbered past the list. Such an answer is not shown, and the
    /// caller falls back to its own.
    /// </summary>
    public string? Restore(string? text)
    {
        if (text is null) return null;

        var known = true;

        var restored = Token().Replace(text, match =>
        {
            var at = int.Parse(match.Groups["n"].Value) - 1;

            if (at >= 0 && at < _names.Length) return _names[at];

            known = false;

            return match.Value;
        });

        // Looked for in what the model wrote, with the sound stand-ins taken
        // out, and not in the answer with the names back in: a place may be
        // called anything, including something shaped like a stand-in.
        if (!known || Leftover().IsMatch(Token().Replace(text, string.Empty))) return null;

        return restored;
    }

    private string Alias(string name)
    {
        var at = Array.IndexOf(_names, name);

        return at < 0 ? name : $"{Stem}{at + 1}";
    }

    /// <summary>The stand-in exactly as it was given out. Capped at four digits: nobody has more places than that, and a longer run is not one of ours.</summary>
    [GeneratedRegex(@"МЕСТО_(?<n>\d{1,4})(?!\d)")]
    private static partial Regex Token();

    /// <summary>
    /// A stand-in the model did not leave alone: put into another grammatical
    /// case, or lower case, or left without its number, or with its
    /// underscore dropped. The last is looked for in capitals only, the way
    /// the stand-in was given out, so a sentence about «месте 2 часа» stands.
    /// </summary>
    [GeneratedRegex(@"(?i:мест[а-яё]{0,3}_)|МЕСТО[ \u00a0]?\d", RegexOptions.CultureInvariant)]
    private static partial Regex Leftover();
}
