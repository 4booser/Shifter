using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Records;

/// <summary>A place as the file names it.</summary>
public sealed record PlaceRecord(string Key, string Name, string Currency, string? Colour);

/// <summary>A shift template as the file names it, tied to its place by the place's key.</summary>
public sealed record TemplateRecord(
    string Key, string Name, string Place, TimeOnly Start, TimeOnly End, SalaryPeriod Period, decimal Amount);

/// <summary>A sales position as the file names it.</summary>
public sealed record SaleRecord(string Key, string Name, decimal Price, decimal? Percentage);

/// <summary>One shift on a day, by its template's key.</summary>
public sealed record ShiftRecord(string Template, bool Worked);

/// <summary>What one position sold on a day, by its key.</summary>
public sealed record DaySaleRecord(string Item, int Quantity);

/// <summary>A day as the file names it, its figures already held to the rules a save of the day answers to.</summary>
public sealed record DayRecord(
    DateOnly Date, IReadOnlyList<ShiftRecord> Shifts, decimal? Tips, string? Note, IReadOnlyList<DaySaleRecord> Sales);

/// <summary>Why a records file cannot be restored from: every problem found, each with where in the file it is.</summary>
public sealed class RecordsFileException(IReadOnlyList<string> problems)
    : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// Somebody's records as a file: places, shift templates, sales positions and days, tied to one another by keys that
/// live only inside the file. Read whole and held to the rules the app holds the same things to, so that a file the
/// app would refuse a piece of is refused before anything is written, and not halfway through.
/// </summary>
public sealed partial class RecordsFile
{
    /// <summary>The one shape of the file there is.</summary>
    public const int CurrentVersion = 1;

    /// <summary>How many problems are listed before the rest are only counted.</summary>
    private const int ProblemsShown = 30;

    public required IReadOnlyList<PlaceRecord> Places { get; init; }
    public required IReadOnlyList<TemplateRecord> Templates { get; init; }
    public required IReadOnlyList<SaleRecord> Sales { get; init; }
    public required IReadOnlyList<DayRecord> Days { get; init; }

    // Strict on purpose: a key the reader does not know is a file written for
    // some other reader, or a typo that would otherwise drop a figure without
    // a word, and either way the person is better served by being told.
    private static readonly JsonSerializerOptions Strict = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        NumberHandling = JsonNumberHandling.Strict,
    };

    /// <summary>The file as the restore understands it, or <see cref="RecordsFileException"/> saying why it is not one.</summary>
    public static RecordsFile Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new RecordsFileException(["The file is empty."]);

        Wire? wire;

        try
        {
            wire = JsonSerializer.Deserialize<Wire>(text, Strict);
        }
        catch (JsonException exception)
        {
            // The serializer's own words name the .NET types it was filling;
            // the path is what somebody holding the file can act on.
            throw new RecordsFileException([$"{exception.Path ?? "$"}: {Plain(exception)}"]);
        }

        if (wire is null) throw new RecordsFileException(["The file holds null rather than records."]);

        return new Checker().Check(wire);
    }

    private static string Plain(JsonException exception)
    {
        string message = exception.Message;

        if (message.Contains("could not be mapped", StringComparison.Ordinal))
            return "this key is not part of the format.";

        // «…was missing required properties including: 'shifts'.»
        if (Missing().Match(message) is { Success: true } missing)
            return $"a required key is missing: {missing.Groups[1].Value}.";

        if (message.Contains("Duplicate", StringComparison.Ordinal))
            return "a key is given twice.";

        // «The property or field 'Name' on type '…' doesn't allow setting null values.»
        if (message.Contains("null values", StringComparison.Ordinal))
            return "null where a value is required.";

        // «The JSON value could not be converted to System.Decimal.»
        if (message.Contains("could not be converted", StringComparison.Ordinal))
            return "a value of the wrong kind here: text where a number belongs, or the other way round.";

        // What is left is JSON that is not JSON, and the reader's own words up
        // to where it puts the path say what is wrong plainly enough.
        int path = message.IndexOf(" Path:", StringComparison.Ordinal);

        return path > 0 ? message[..path] : message;
    }

    [GeneratedRegex("missing required properties including: ([^.]+)\\.")]
    private static partial Regex Missing();

    /// <summary>Walks the file once, collecting every problem rather than stopping at the first.</summary>
    private sealed class Checker
    {
        private readonly List<string> _problems = [];

        private void Problem(string where, string what) => _problems.Add($"{where}: {what}");

        public RecordsFile Check(Wire wire)
        {
            if (wire.Version != CurrentVersion)
                Problem("version", $"must be {CurrentVersion}; this reader knows no other.");

            List<PlaceRecord> places = Places(wire.Places ?? []);
            HashSet<string> placeKeys = places.Select(place => place.Key).ToHashSet(StringComparer.Ordinal);

            List<TemplateRecord> templates = Templates(wire.Templates ?? [], placeKeys);
            List<SaleRecord> sales = Sales(wire.Sales ?? []);
            List<DayRecord> days = Days(
                wire.Days ?? [],
                templates.Select(template => template.Key).ToHashSet(StringComparer.Ordinal),
                sales.Select(sale => sale.Key).ToHashSet(StringComparer.Ordinal));

            if (_problems.Count > 0)
            {
                List<string> shown = _problems.Take(ProblemsShown).ToList();

                if (_problems.Count > ProblemsShown) shown.Add($"…and {_problems.Count - ProblemsShown} more.");

                throw new RecordsFileException(shown);
            }

            return new RecordsFile { Places = places, Templates = templates, Sales = sales, Days = days };
        }

        /// <summary>Whether a key is one the section has not had yet; says so where it is not.</summary>
        private bool Key(string where, string key, HashSet<string> seen)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                Problem(where + ".key", "is empty.");

                return false;
            }

            if (!seen.Add(key))
            {
                Problem(where + ".key", $"\"{key}\" is used twice in this section.");

                return false;
            }

            return true;
        }

        private List<PlaceRecord> Places(WirePlace?[] wires)
        {
            List<PlaceRecord> places = [];
            HashSet<string> keys = new(StringComparer.Ordinal);
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

            for (int at = 0; at < wires.Length; at++)
            {
                string where = $"places[{at}]";

                if (wires[at] is not WirePlace wire)
                {
                    Problem(where, "is null.");

                    continue;
                }

                bool fine = Key(where, wire.Key, keys);
                string name = wire.Name.Trim();

                // The same limits the place form holds a name to.
                if (name.Length == 0) { Problem(where + ".name", "is empty."); fine = false; }
                else if (wire.Name.Length > LocationHandler.NameLimit)
                {
                    Problem(where + ".name", $"is longer than {LocationHandler.NameLimit} characters.");
                    fine = false;
                }
                // Places are found by name, so two of one name would be one place.
                else if (!names.Add(name))
                {
                    Problem(where + ".name", $"\"{name}\" names another place of the file as well.");
                    fine = false;
                }

                string currency = wire.Currency.Trim().ToUpperInvariant();

                // As the place form has it: three letters of a real currency,
                // or nothing for whatever the app is set to.
                if (currency.Length != 0 && (currency.Length != 3 || !Money.IsoCurrencies.Contains(currency)))
                {
                    Problem(where + ".currency", "must be an ISO 4217 code such as UAH, or empty.");
                    fine = false;
                }

                string? colour = wire.Colour?.Trim();

                if (colour is not null && !HexColour().IsMatch(colour))
                {
                    Problem(where + ".colour", "must look like #5B3A6B.");
                    fine = false;
                }

                if (fine) places.Add(new PlaceRecord(wire.Key, name, currency, colour?.ToUpperInvariant()));
            }

            return places;
        }

        private List<TemplateRecord> Templates(WireTemplate?[] wires, HashSet<string> places)
        {
            List<TemplateRecord> templates = [];
            HashSet<string> keys = new(StringComparer.Ordinal);
            // Per place, by the same comparison the restore finds a template by.
            Dictionary<string, HashSet<string>> named = new(StringComparer.Ordinal);

            for (int at = 0; at < wires.Length; at++)
            {
                string where = $"templates[{at}]";

                if (wires[at] is not WireTemplate wire)
                {
                    Problem(where, "is null.");

                    continue;
                }

                bool fine = Key(where, wire.Key, keys);

                if (!places.Contains(wire.Place))
                {
                    Problem(where + ".place", $"\"{wire.Place}\" is not the key of a place in this file.");
                    fine = false;
                }

                SalaryPeriod? period = wire.Pay.Period switch
                {
                    "hour" => SalaryPeriod.Hour,
                    "day" => SalaryPeriod.Day,
                    "week" => SalaryPeriod.Week,
                    "month" => SalaryPeriod.Month,
                    _ => null,
                };

                if (period is null)
                {
                    Problem(where + ".pay.period", "must be one of hour, day, week, month.");
                    fine = false;
                }

                // The template form's own rules: a name it would keep, hours
                // as HH:mm that differ (an end before the start is a shift past
                // midnight, as everywhere in the app), a rate it would keep.
                if (ShiftHandler.Refusal(new ShiftCreateDto(
                        wire.Name, null, null, wire.Start, wire.End, wire.Pay.Period, wire.Pay.Amount, 0)) is { } refusal)
                {
                    Problem(where, refusal.Message);
                    fine = false;
                }

                string name = wire.Name.Trim();

                // Found by name and place, so two alike would be one template.
                if (fine && !(named.TryGetValue(wire.Place, out HashSet<string>? names)
                        ? names
                        : named[wire.Place] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(name))
                {
                    Problem(where + ".name", $"\"{name}\" names another template at the same place as well.");
                    fine = false;
                }

                if (!fine) continue;

                templates.Add(new TemplateRecord(
                    wire.Key,
                    name,
                    wire.Place,
                    TimeOnly.ParseExact(wire.Start, "HH:mm", CultureInfo.InvariantCulture),
                    TimeOnly.ParseExact(wire.End, "HH:mm", CultureInfo.InvariantCulture),
                    period!.Value,
                    wire.Pay.Amount));
            }

            return templates;
        }

        private List<SaleRecord> Sales(WireSale?[] wires)
        {
            List<SaleRecord> sales = [];
            HashSet<string> keys = new(StringComparer.Ordinal);
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

            for (int at = 0; at < wires.Length; at++)
            {
                string where = $"sales[{at}]";

                if (wires[at] is not WireSale wire)
                {
                    Problem(where, "is null.");

                    continue;
                }

                bool fine = Key(where, wire.Key, keys);
                string name = wire.Name.Trim();

                // The position form's rules.
                if (name.Length == 0) { Problem(where + ".name", "is empty."); fine = false; }
                else if (wire.Name.Length > SalesHandler.NameLimit)
                {
                    Problem(where + ".name", $"is longer than {SalesHandler.NameLimit} characters.");
                    fine = false;
                }
                else if (!names.Add(name))
                {
                    Problem(where + ".name", $"\"{name}\" names another position of the file as well.");
                    fine = false;
                }

                if (wire.Price < 0m) { Problem(where + ".price", "cannot be negative."); fine = false; }
                else if (MoneyLimits.Exceeds(wire.Price)) { Problem(where + ".price", MoneyLimits.TooLarge); fine = false; }

                if (wire.Percentage is < 0m or > 100m)
                {
                    Problem(where + ".percentage", "must be between 0 and 100.");
                    fine = false;
                }

                if (fine) sales.Add(new SaleRecord(wire.Key, name, wire.Price, wire.Percentage));
            }

            return sales;
        }

        private List<DayRecord> Days(WireDay?[] wires, HashSet<string> templates, HashSet<string> positions)
        {
            List<DayRecord> days = [];
            HashSet<DateOnly> dates = [];

            for (int at = 0; at < wires.Length; at++)
            {
                string where = $"days[{at}]";

                if (wires[at] is not WireDay wire)
                {
                    Problem(where, "is null.");

                    continue;
                }

                bool fine = true;

                if (!DateOnly.TryParseExact(wire.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
                {
                    Problem(where + ".date", $"\"{wire.Date}\" is not a date written as yyyy-MM-dd.");
                    fine = false;
                }
                else if (!dates.Add(date))
                {
                    Problem(where + ".date", $"{wire.Date} is in the file twice.");
                    fine = false;
                }

                List<ShiftRecord> shifts = [];
                HashSet<string> placed = new(StringComparer.Ordinal);

                for (int index = 0; index < wire.Shifts.Length; index++)
                {
                    string spot = $"{where}.shifts[{index}]";

                    if (wire.Shifts[index] is not WireShift shift) { Problem(spot, "is null."); fine = false; continue; }

                    if (!templates.Contains(shift.Template))
                    {
                        Problem(spot + ".template", $"\"{shift.Template}\" is not the key of a template in this file.");
                        fine = false;
                    }
                    // A day holds a template once, as everywhere in the app.
                    else if (!placed.Add(shift.Template))
                    {
                        Problem(spot + ".template", $"\"{shift.Template}\" is on this day twice.");
                        fine = false;
                    }

                    shifts.Add(new ShiftRecord(shift.Template, shift.Worked));
                }

                List<DaySaleRecord> sold = [];
                HashSet<string> sellers = new(StringComparer.Ordinal);
                WireDaySale?[] lines = wire.Sales ?? [];

                for (int index = 0; index < lines.Length; index++)
                {
                    string spot = $"{where}.sales[{index}]";

                    if (lines[index] is not WireDaySale line) { Problem(spot, "is null."); fine = false; continue; }

                    if (!positions.Contains(line.Item))
                    {
                        Problem(spot + ".item", $"\"{line.Item}\" is not the key of a sales position in this file.");
                        fine = false;
                    }
                    else if (!sellers.Add(line.Item))
                    {
                        Problem(spot + ".item", $"\"{line.Item}\" is on this day twice.");
                        fine = false;
                    }

                    if (line.Quantity < 0) { Problem(spot + ".quantity", "cannot be negative."); fine = false; }

                    // Nothing sold is the same as not listing it, as a save of
                    // the day has it.
                    if (line.Quantity > 0) sold.Add(new DaySaleRecord(line.Item, line.Quantity));
                }

                // The day panel's own rules for the tips and the note.
                DaySaveDto figures = new(null, null, wire.Tips, null, null, null, wire.Note);

                if (DayRules.Refusal(figures) is { } refusal)
                {
                    Problem(where, refusal.Message);
                    fine = false;
                }

                if (!fine) continue;

                days.Add(new DayRecord(
                    date,
                    shifts,
                    DayRules.Rounded(figures).tips,
                    string.IsNullOrWhiteSpace(wire.Note) ? null : wire.Note.Trim(),
                    sold));
            }

            return days;
        }
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();

    // The file as it is written. Classes with required members rather than
    // records, so that a key left out is reported as missing instead of
    // arriving as a default nobody wrote.

    private sealed class Wire
    {
        [JsonPropertyName("version")] public required int Version { get; init; }
        [JsonPropertyName("places")] public WirePlace?[]? Places { get; init; }
        [JsonPropertyName("templates")] public WireTemplate?[]? Templates { get; init; }
        [JsonPropertyName("sales")] public WireSale?[]? Sales { get; init; }
        [JsonPropertyName("days")] public WireDay?[]? Days { get; init; }
    }

    private sealed class WirePlace
    {
        [JsonPropertyName("key")] public required string Key { get; init; }
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("currency")] public required string Currency { get; init; }
        [JsonPropertyName("colour")] public string? Colour { get; init; }
    }

    private sealed class WireTemplate
    {
        [JsonPropertyName("key")] public required string Key { get; init; }
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("place")] public required string Place { get; init; }
        [JsonPropertyName("start")] public required string Start { get; init; }
        [JsonPropertyName("end")] public required string End { get; init; }
        [JsonPropertyName("pay")] public required WirePay Pay { get; init; }
    }

    private sealed class WirePay
    {
        [JsonPropertyName("period")] public required string Period { get; init; }
        [JsonPropertyName("amount")] public required decimal Amount { get; init; }
    }

    private sealed class WireSale
    {
        [JsonPropertyName("key")] public required string Key { get; init; }
        [JsonPropertyName("name")] public required string Name { get; init; }
        [JsonPropertyName("price")] public required decimal Price { get; init; }
        [JsonPropertyName("percentage")] public decimal? Percentage { get; init; }
    }

    private sealed class WireDay
    {
        [JsonPropertyName("date")] public required string Date { get; init; }
        [JsonPropertyName("shifts")] public required WireShift?[] Shifts { get; init; }
        [JsonPropertyName("tips")] public decimal? Tips { get; init; }
        [JsonPropertyName("note")] public string? Note { get; init; }
        [JsonPropertyName("sales")] public WireDaySale?[]? Sales { get; init; }
    }

    private sealed class WireShift
    {
        [JsonPropertyName("template")] public required string Template { get; init; }
        [JsonPropertyName("worked")] public required bool Worked { get; init; }
    }

    private sealed class WireDaySale
    {
        [JsonPropertyName("item")] public required string Item { get; init; }
        [JsonPropertyName("quantity")] public required int Quantity { get; init; }
    }
}
