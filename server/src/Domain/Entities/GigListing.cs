namespace Shifter.Domain.Entities;

/// <summary>The trade a one-off shift asks for.</summary>
public enum GigCategory
{
    Bartender = 0,
    Barback = 1,
    Barista = 2,
    Waiter = 3,
    Runner = 4,
    Host = 5,
    Cashier = 6,
    CookHot = 7,
    CookCold = 8,
    Prep = 9,
    Pizzaiolo = 10,
    Sushi = 11,
    Pastry = 12,
    Baker = 13,
    Dishwasher = 14,
    Courier = 15,
    Catering = 16,
    FloorManager = 17,
    Managing = 18,
    Chef = 19,
    SousChef = 20,
    ShiftLead = 21,
    Sommelier = 22,
    Busser = 23,
    CookUniversal = 24,
    Grill = 25,
    Wok = 26,
    Cleaner = 27,
    Storekeeper = 28,
    Administrator = 29,
    Hookah = 30,
    Shawarma = 31,
    Butcher = 32,
    Security = 33,
    Dj = 34,
    Promoter = 35,
}

/// <summary>One night's cover, or a seat on the roster.</summary>
public enum GigEmployment
{
    Freelance = 0,
    Permanent = 1,
}

public enum GigStatus
{
    Open = 0,
    /// <summary>Everyone needed has been found; stays visible to its people.</summary>
    Filled = 1,
    /// <summary>Withdrawn by the owner; hidden from the board.</summary>
    Closed = 2,
}

/// <summary>One freelance shift somebody needs covered: a date, a slot, a rate and a venue.</summary>
public sealed class GigListing
{
    public const int TitleMax = 80;
    public const int ScheduleMax = 80;
    public const int MinPhotos = 3;
    public const int MaxPhotos = 6;
    /// <summary>Base64 budget per photo — a client-side 900px JPEG fits well under it.</summary>
    public const int PhotoBudget = 220_000;

    /// <summary>The shortest side a photograph of a place may have.</summary>
    public const int MinPhotoSide = 64;
    public const int VenueMax = 60;
    public const int CityMax = 40;
    public const int DetailsMax = 600;
    public const int MaxSlots = 20;

    public int Id { get; set; }

    public int OwnerUserId { get; set; }
    public User? Owner { get; set; }

    /// <summary>Where the shift happens: "Bar Dym", "Кофейня на Подоле".</summary>
    public required string Venue { get; set; }

    public GigCategory Category { get; set; }

    public GigEmployment Employment { get; set; } = GigEmployment.Freelance;

    /// <summary>The venue, seen: at least three photos, JSON array of small JPEG data URLs the client already shrank.</summary>
    public string PhotosJson { get; set; } = "[]";

    /// <summary>Permanent roles: the rhythm in the venue's words — "2/2", "5/2 с 10:00".</summary>
    public string? Schedule { get; set; }

    /// <summary>What the board calls it: "Бармен на закрытие", "Пицца-смена".</summary>
    public required string Title { get; set; }

    public string? Details { get; set; }

    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }

    /// <summary>The money, in the owner's words: per hour or for the whole shift.</summary>
    public decimal PayAmount { get; set; }

    /// <summary>"hour" or "shift".</summary>
    public required string PayPeriod { get; set; }

    /// <summary>Percent of sales on top of (or instead of) the base — hospitality's oldest sweetener.</summary>
    public decimal? PayPercent { get; set; }

    public required string City { get; set; }

    /// <summary>How many people this listing needs. Accepted responses count against it.</summary>
    public int Slots { get; set; } = 1;

    /// <summary>Somebody has not turned up and the shift starts in two hours.</summary>
    public bool Urgent { get; set; }

    /// <summary>Set once the push has gone out, so a listing edited three times does not wake the same people three times.</summary>
    public DateTime? AlertedAt { get; set; }

    public GigStatus Status { get; set; } = GigStatus.Open;

    /// <summary>Taken off the board by the team, or by enough complaints from people with a history. Apart from Status, which is the owner's: reopening a listing does not bring back one that was taken down.</summary>
    public DateTime? HiddenAt { get; set; }

    /// <summary>The half of the share link that cannot be guessed.</summary>
    public string ShareSlug { get; set; } = NewSlug();

    /// <summary>Twelve characters of base32 — short enough to paste, far too much to walk.</summary>
    public static string NewSlug()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        byte[] bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);

        return string.Concat(bytes.Select(b => alphabet[b % alphabet.Length]));
    }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<GigResponse>? Responses { get; set; }
}
