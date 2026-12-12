namespace Shifter.Domain.Entities;

/// <summary>One photograph of a listing's venue, kept apart from the listing so that a list of listings does not carry
/// every picture in it, and served at an address of its own that a browser or a phone can keep.</summary>
public sealed class GigPhoto
{
    /// <summary>The length of <see cref="Key"/>: 128 random bits written as hex.</summary>
    public const int KeyLength = 32;

    public int Id { get; set; }

    public int ListingId { get; set; }
    public GigListing? Listing { get; set; }

    /// <summary>The photo's address. Random rather than counted, because the address is served to anybody who has
    /// it, without a sign-in: a picture's tag in a page and a phone's image view cannot send one.</summary>
    public string Key { get; set; } = NewKey();

    /// <summary>Where it stands among its listing's photos, the first one being the card's cover.</summary>
    public int Position { get; set; }

    /// <summary>The JPEG itself, as the client shrank it.</summary>
    public byte[] Data { get; set; } = [];

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public static string NewKey() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
}
