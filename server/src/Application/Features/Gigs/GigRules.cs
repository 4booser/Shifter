using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Gigs;

/// <summary>The pure half of the board: validation and vocabulary, no I/O.</summary>
public static class GigRules
{
    /// <summary>Wire names, stable across languages; the UI translates them.</summary>
    public static readonly IReadOnlyDictionary<GigCategory, string> CategoryNames =
        new Dictionary<GigCategory, string>
        {
            [GigCategory.Bartender] = "bartender",
            [GigCategory.Barback] = "barback",
            [GigCategory.Barista] = "barista",
            [GigCategory.Waiter] = "waiter",
            [GigCategory.Runner] = "runner",
            [GigCategory.Host] = "host",
            [GigCategory.Cashier] = "cashier",
            [GigCategory.CookHot] = "cook-hot",
            [GigCategory.CookCold] = "cook-cold",
            [GigCategory.Prep] = "prep",
            [GigCategory.Pizzaiolo] = "pizzaiolo",
            [GigCategory.Sushi] = "sushi",
            [GigCategory.Pastry] = "pastry",
            [GigCategory.Baker] = "baker",
            [GigCategory.Dishwasher] = "dishwasher",
            [GigCategory.Courier] = "courier",
            [GigCategory.Catering] = "catering",
            [GigCategory.FloorManager] = "floor-manager",
            [GigCategory.Managing] = "managing",
            [GigCategory.Chef] = "chef",
            [GigCategory.SousChef] = "sous-chef",
            [GigCategory.ShiftLead] = "shift-lead",
            [GigCategory.Sommelier] = "sommelier",
            [GigCategory.Busser] = "busser",
            [GigCategory.CookUniversal] = "cook-universal",
            [GigCategory.Grill] = "grill",
            [GigCategory.Wok] = "wok",
            [GigCategory.Cleaner] = "cleaner",
            [GigCategory.Storekeeper] = "storekeeper",
            [GigCategory.Administrator] = "administrator",
            [GigCategory.Hookah] = "hookah",
            [GigCategory.Shawarma] = "shawarma",
            [GigCategory.Butcher] = "butcher",
            [GigCategory.Security] = "security",
            [GigCategory.Dj] = "dj",
            [GigCategory.Promoter] = "promoter",
        };

    /// <summary>Up to three trades a seeker offers, serialised as wire names.</summary>
    public static string CleanSeekerCategories(string[]? categories)
    {
        var parsed = (categories ?? [])
            .Select(ParseCategory)
            .Distinct()
            .Take(3)
            .Select(category => CategoryNames[category])
            .ToArray();

        if (parsed.Length == 0)
            throw new ValidationException("Pick at least one trade.", ErrorCodes.GigTradesNone);

        return string.Join(',', parsed);
    }

    /// <summary>Human names for the share preview — a chat card reading "bartender" in a Russian sentence looks like a bug…</summary>
    public static readonly IReadOnlyDictionary<GigCategory, string> CategoryRu =
        new Dictionary<GigCategory, string>
        {
            [GigCategory.Bartender] = "бармен",
            [GigCategory.Barback] = "барбек",
            [GigCategory.Barista] = "бариста",
            [GigCategory.Waiter] = "официант",
            [GigCategory.Runner] = "раннер",
            [GigCategory.Host] = "хостес",
            [GigCategory.Cashier] = "кассир",
            [GigCategory.CookHot] = "повар горячего цеха",
            [GigCategory.CookCold] = "повар холодного цеха",
            [GigCategory.Prep] = "заготовщик",
            [GigCategory.Pizzaiolo] = "пиццайоло",
            [GigCategory.Sushi] = "сушист",
            [GigCategory.Pastry] = "кондитер",
            [GigCategory.Baker] = "пекарь",
            [GigCategory.Dishwasher] = "посудомойщик",
            [GigCategory.Courier] = "курьер",
            [GigCategory.Catering] = "кейтеринг",
            [GigCategory.FloorManager] = "менеджер зала",
            [GigCategory.Managing] = "управляющий",
            [GigCategory.Chef] = "шеф-повар",
            [GigCategory.SousChef] = "су-шеф",
            [GigCategory.ShiftLead] = "старший смены",
            [GigCategory.Sommelier] = "сомелье",
            [GigCategory.Busser] = "сборщик столов",
            [GigCategory.CookUniversal] = "повар-универсал",
            [GigCategory.Grill] = "гриль",
            [GigCategory.Wok] = "вок-повар",
            [GigCategory.Cleaner] = "уборщик",
            [GigCategory.Storekeeper] = "кладовщик",
            [GigCategory.Administrator] = "администратор",
            [GigCategory.Hookah] = "кальянщик",
            [GigCategory.Shawarma] = "шаурмист",
            [GigCategory.Butcher] = "мясник-обвальщик",
            [GigCategory.Security] = "охранник",
            [GigCategory.Dj] = "диджей",
            [GigCategory.Promoter] = "промоутер",
        };

    /// <summary>The same list in Ukrainian, for the same reason.</summary>
    public static readonly IReadOnlyDictionary<GigCategory, string> CategoryUk =
        new Dictionary<GigCategory, string>
        {
            [GigCategory.Bartender] = "бармен",
            [GigCategory.Barback] = "барбек",
            [GigCategory.Barista] = "бариста",
            [GigCategory.Waiter] = "офіціант",
            [GigCategory.Runner] = "раннер",
            [GigCategory.Host] = "хостес",
            [GigCategory.Cashier] = "касир",
            [GigCategory.CookHot] = "кухар гарячого цеху",
            [GigCategory.CookCold] = "кухар холодного цеху",
            [GigCategory.Prep] = "заготівельник",
            [GigCategory.Pizzaiolo] = "піцайоло",
            [GigCategory.Sushi] = "сушист",
            [GigCategory.Pastry] = "кондитер",
            [GigCategory.Baker] = "пекар",
            [GigCategory.Dishwasher] = "посудомийник",
            [GigCategory.Courier] = "курʼєр",
            [GigCategory.Catering] = "кейтеринг",
            [GigCategory.FloorManager] = "менеджер залу",
            [GigCategory.Managing] = "керуючий",
            [GigCategory.Chef] = "шеф-кухар",
            [GigCategory.SousChef] = "су-шеф",
            [GigCategory.ShiftLead] = "старший зміни",
            [GigCategory.Sommelier] = "сомельє",
            [GigCategory.Busser] = "збирач столів",
            [GigCategory.CookUniversal] = "кухар-універсал",
            [GigCategory.Grill] = "гриль",
            [GigCategory.Wok] = "вок-кухар",
            [GigCategory.Cleaner] = "прибиральник",
            [GigCategory.Storekeeper] = "комірник",
            [GigCategory.Administrator] = "адміністратор",
            [GigCategory.Hookah] = "кальянник",
            [GigCategory.Shawarma] = "шаурміст",
            [GigCategory.Butcher] = "мʼясник-обвалювальник",
            [GigCategory.Security] = "охоронець",
            [GigCategory.Dj] = "діджей",
            [GigCategory.Promoter] = "промоутер",
        };

    public static GigCategory ParseCategory(string? value)
    {
        foreach (var (category, name) in CategoryNames)
            if (name == value?.Trim().ToLowerInvariant())
                return category;

        throw new ValidationException("Unknown category.", ErrorCodes.GigCategory);
    }

    public static string CleanRequired(string? value, int max, string what)
    {
        var cleaned = value?.Trim() ?? "";

        if (cleaned.Length == 0) throw new ValidationException($"{what} is required.", ErrorCodes.FieldRequired);
        if (cleaned.Length > max) throw new ValidationException($"{what} must be at most {max} characters.", ErrorCodes.FieldTooLong);

        return cleaned;
    }

    public static string? CleanOptional(string? value, int max, string what)
    {
        var cleaned = value?.Trim();

        if (string.IsNullOrEmpty(cleaned)) return null;
        if (cleaned.Length > max) throw new ValidationException($"{what} must be at most {max} characters.", ErrorCodes.FieldTooLong);

        return cleaned;
    }

    public static string ParsePayPeriod(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "hour" => "hour",
        "shift" => "shift",
        "month" => "month",
        _ => throw new ValidationException("pay_period must be hour, shift or month.", ErrorCodes.GigPayPeriod),
    };

    public static GigEmployment ParseEmployment(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "freelance" => GigEmployment.Freelance,
        "permanent" => GigEmployment.Permanent,
        _ => throw new ValidationException("employment must be freelance or permanent.", ErrorCodes.GigEmployment),
    };

    /// <summary>Three to six photos, each a small JPEG data URL the client shrank or the address of one already kept.</summary>
    /// <remarks>An address is how a listing being edited says "keep this one": it was handed out by the server
    /// in the listing itself, and sending it back costs a line instead of the picture. Whether that photo is the
    /// caller's to reuse is for the service to check against the database.</remarks>
    public static GigPhotoEntry[] CleanPhotos(string[]? photos)
    {
        var list = (photos ?? []).Where(entry => !string.IsNullOrWhiteSpace(entry)).Select(entry => entry.Trim()).ToArray();

        if (list.Length < GigListing.MinPhotos)
            throw new ValidationException($"At least {GigListing.MinPhotos} photos of the venue.", PhotosFew);

        if (list.Length > GigListing.MaxPhotos)
            throw new ValidationException($"At most {GigListing.MaxPhotos} photos.", PhotosMany);

        var entries = new GigPhotoEntry[list.Length];

        for (var at = 0; at < list.Length; at++)
        {
            var photo = list[at];

            if (PhotoKeyOf(photo) is string key)
            {
                entries[at] = new GigPhotoEntry(key, null);

                continue;
            }

            if (!photo.StartsWith(JpegPrefix, StringComparison.Ordinal))
                throw new ValidationException("Photos are JPEG data URLs shrunk by the client.", PhotoFormat);

            if (photo.Length > GigListing.PhotoBudget)
                throw new ValidationException("A photo is too heavy — the client should have shrunk it.", PhotoHeavy);

            byte[] bytes;

            try
            {
                bytes = Convert.FromBase64String(photo[JpegPrefix.Length..]);
            }
            catch (FormatException)
            {
                throw new ValidationException("Photos are JPEG data URLs shrunk by the client.", PhotoFormat);
            }

            var side = JpegSide(bytes);

            if (side is not null && side < GigListing.MinPhotoSide)
                throw new ValidationException(
                    $"A photo is {side}px on its short side — the board needs a picture somebody can look at.",
                    PhotoTiny);

            entries[at] = new GigPhotoEntry(null, bytes);
        }

        return entries;
    }

    private const string JpegPrefix = "data:image/jpeg;base64,";

    /// <summary>Where a listing's photo is served, below the API's own root.</summary>
    public const string PhotoPath = "/shifter/v1/gigs/photos/";

    /// <summary>The key in a photo's address: the address as the server gave it, with or without its origin, or the
    /// key alone. Null for anything else, a data URL among them.</summary>
    public static string? PhotoKeyOf(string value)
    {
        var at = value.LastIndexOf(PhotoPath, StringComparison.Ordinal);
        var key = at >= 0 ? value[(at + PhotoPath.Length)..] : value;

        return key.Length == GigPhoto.KeyLength && key.All(char.IsAsciiHexDigitLower) ? key : null;
    }

    public const string PhotosFew = "gig.photos_few";
    public const string PhotosMany = "gig.photos_many";
    public const string PhotoFormat = "gig.photo_format";
    public const string PhotoHeavy = "gig.photo_heavy";
    public const string PhotoTiny = "gig.photo_tiny";
    public const string PhotoUnknown = "gig.photo_unknown";

    /// <summary>The shorter side of a JPEG, read from its frame header.</summary>
    private static int? JpegSide(byte[] bytes)
    {
        // 0xFFD8 opens the file; then a chain of markers, each with a
        // two-byte length, until a start-of-frame carries the size.
        var at = 2;

        while (at + 9 < bytes.Length)
        {
            if (bytes[at] != 0xFF) return null;

            var marker = bytes[at + 1];
            var length = (bytes[at + 2] << 8) | bytes[at + 3];

            // SOF0..SOF15, minus the four that are not frames at all.
            if (marker >= 0xC0 && marker <= 0xCF
                && marker != 0xC4 && marker != 0xC8 && marker != 0xCC && marker != 0xC9)
            {
                var height = (bytes[at + 5] << 8) | bytes[at + 6];
                var width = (bytes[at + 7] << 8) | bytes[at + 8];

                return Math.Min(height, width);
            }

            if (length < 2) return null;

            at += 2 + length;
        }

        return null;
    }

    public static (TimeOnly Start, TimeOnly End) ParseSlot(string? start, string? end)
    {
        if (!TimeOnly.TryParseExact(start, "HH:mm", out var from))
            throw new ValidationException("start must be HH:mm.", ErrorCodes.TimeFormat);
        if (!TimeOnly.TryParseExact(end, "HH:mm", out var to))
            throw new ValidationException("end must be HH:mm.", ErrorCodes.TimeFormat);
        if (from == to)
            throw new ValidationException("A gig cannot start and end at the same minute.", ErrorCodes.GigSameMinute);

        return (from, to);
    }

    /// <summary>The pay is a base, a percent of sales, or both — but never neither.</summary>
    public static decimal? ValidatePay(decimal amount, decimal? percent)
    {
        if (amount < 0)
            throw new ValidationException("The base pay cannot be negative.", ErrorCodes.GigPayNegative);

        if (percent is decimal value)
        {
            if (value is <= 0 or > 100)
                throw new ValidationException("A percent lives between 0 and 100.", ErrorCodes.GigPercentRange);

            return Math.Round(value, 1);
        }

        if (amount <= 0)
            throw new ValidationException("Name a base pay, a percent of sales, or both.", ErrorCodes.GigPayNone);

        return null;
    }

    /// <summary>The chip vocabulary, one set per direction; unknown chips are dropped, not stored.</summary>
    public static readonly string[] WorkerChips = ["punctual", "fast", "self-starter", "would-rehire"];
    public static readonly string[] EmployerChips = ["pays-on-time", "as-promised", "good-crew", "would-return"];

    public static string? CleanChips(string[]? chips, bool byEmployer)
    {
        var allowed = byEmployer ? WorkerChips : EmployerChips;
        var kept = (chips ?? []).Where(chip => allowed.Contains(chip)).Distinct().Take(4).ToArray();

        return kept.Length == 0 ? null : string.Join(',', kept);
    }

    /// <summary>A response must carry at least one way to reach the person — a reply the owner cannot answer is noise for…</summary>
    public static (string? Phone, string? Telegram) CleanContacts(
        string? phone, string? telegram, bool required = true)
    {
        var cleanPhone = CleanOptional(phone, GigResponse.ContactMax, "Phone");
        var cleanTelegram = CleanOptional(telegram, GigResponse.ContactMax, "Telegram");

        if (required && cleanPhone is null && cleanTelegram is null)
            throw new ValidationException("Share a phone or a Telegram — the venue has to be able to reach you.", ErrorCodes.GigReplyContacts);

        return (cleanPhone, cleanTelegram);
    }
}

/// <summary>One photo a save asked for: the key of one already kept, or the bytes of a new one.</summary>
public sealed record GigPhotoEntry(string? Key, byte[]? Data);
