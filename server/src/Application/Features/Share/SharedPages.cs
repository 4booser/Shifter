using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Shifter.Application.Features.Gigs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Share;

/// <summary>A listing's cover photo: its bytes and the key that changes when the picture does.</summary>
public sealed record SharedPhoto(string Key, byte[] Data);

/// <summary>What the pages a stranger opens are made of: a shared shift at /g/{slug} and somebody's record at /c/{slug}.</summary>
public sealed class SharedPages
{
    private readonly ShifterDbContext _db;
    private readonly ModerationOptions _moderation;

    public SharedPages(ShifterDbContext db, IOptions<ModerationOptions> moderation)
    {
        _db = db;
        _moderation = moderation.Value;
    }

    /// <summary>The listing behind a public link, when it may have a public page at all.</summary>
    public Task<GigListing?> ListingAsync(string slug, CancellationToken ct)
    {
        // Nobody reviews a listing before it goes up, so a page anybody can
        // open, with the text and the photos served from this domain, waits
        // until the account behind it has been around for a while. Taken
        // down, or posted by an account the board is closed to, it is not
        // there either. Inside the app the board shows it from the start.
        DateTime established = DateTime.UtcNow.AddDays(-Math.Max(0, _moderation.NewAccountDays));

        return _db.GigListings
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.ShareSlug == slug
                && row.Status != GigStatus.Closed
                && row.HiddenAt == null
                && row.Owner!.GigBannedAt == null
                // A demonstration's listing is on nobody else's board, so it
                // has no page for strangers either, whatever the wait above.
                && row.Owner.DemoUntil == null
                && row.Owner.CreatedAt <= established, ct);
    }

    public Task<bool> HasPhotoAsync(int listingId, CancellationToken ct)
        => _db.GigPhotos.AnyAsync(photo => photo.ListingId == listingId, ct);

    /// <summary>The listing's first photo, or null when it has none.</summary>
    public Task<SharedPhoto?> CoverAsync(int listingId, CancellationToken ct)
        => _db.GigPhotos
            .AsNoTracking()
            .Where(photo => photo.ListingId == listingId)
            .OrderBy(photo => photo.Position).ThenBy(photo => photo.Id)
            .Select(photo => new SharedPhoto(photo.Key, photo.Data))
            .FirstOrDefaultAsync(ct);

    /// <summary>The account whose record a card link hands out, or null when no account chose that link.</summary>
    public Task<User?> CardOwnerAsync(string slug, CancellationToken ct)
        => _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.CardSlug == slug, ct);
}
