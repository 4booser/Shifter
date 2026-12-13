using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Serilog;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Gigs;

/// <summary>Bound from the "Moderation" section: who looks after the gig board, and how much history an account needs before the board trusts it with more.</summary>
public sealed class ModerationOptions
{
    public const string Section = "Moderation";

    /// <summary>The accounts that read complaints and take things down, as comma-separated user ids. Empty means nobody, and every moderation route answers as if it did not exist.</summary>
    public string AdminUserIds { get; set; } = "";

    /// <summary>How old an account has to be before its listings get a public page, and before its complaints count towards taking something down on their own.</summary>
    public int NewAccountDays { get; set; } = 7;

    /// <summary>Complaints from separate established accounts that take a listing or a card off the board until somebody looks. Zero turns it off.</summary>
    public int HideAfterReports { get; set; } = 3;

    public IReadOnlySet<int> Admins => AdminUserIds
        .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => int.TryParse(value, out int id) ? id : 0)
        .Where(id => id > 0)
        .ToHashSet();

    public bool IsAdmin(int userId) => Admins.Contains(userId);
}

/// <summary>Complaints, blocks and the team's hand on the board.</summary>
public sealed class GigModeration
{
    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;
    private readonly ModerationOptions _options;

    public GigModeration(ShifterDbContext db, IPushNotifier push, IOptions<ModerationOptions> options)
    {
        _db = db;
        _push = push;
        _options = options.Value;
    }

    // ==== A person's own hand: complaining and blocking ====

    public async Task<GigReportAnswerDto> ReportAsync(int userId, GigReportSaveDto request, CancellationToken ct)
    {
        var kind = ParseKind(request.kind);
        var reason = ParseReason(request.reason);
        var text = GigRules.CleanOptional(request.text, GigReport.TextMax, "Text");

        // An account the board is closed to has no complaints to make on it.
        if (await _db.Users.AnyAsync(user => user.Id == userId && user.GigBannedAt != null, ct))
            throw new ForbiddenException("The gig board is closed to this account.", Closed);

        var (targetId, ownerId, label) = await ResolveAsync(userId, kind, request.id, request.slug, ct);

        if (ownerId == userId)
            throw new ValidationException("That one is yours.", ErrorCodes.GigSelf);

        if (await _db.GigReports.AnyAsync(
                row => row.ReporterUserId == userId && row.Kind == kind && row.TargetId == targetId, ct))
        {
            // The complaint was already made; hiding the person, asked for
            // with it this time, still happens.
            if (request.block) await BlockUserAsync(userId, ownerId, kind, label, ct);

            throw new ConflictException("You already reported this.", Reported);
        }

        var report = new GigReport
        {
            ReporterUserId = userId,
            Kind = kind,
            TargetId = targetId,
            TargetUserId = ownerId,
            Reason = reason,
            Text = text,
        };

        _db.GigReports.Add(report);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        // Two taps at the same moment both pass the check above, and the
        // unique index decides between them.
        catch (DbUpdateException error)
            when (error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // The other one is the complaint. Hiding the person, if this one
            // asked for it, still happens, as it does for a complaint made
            // again later; the row that lost is let go first, or saving the
            // block would try it again.
            _db.Entry(report).State = EntityState.Detached;

            if (request.block) await BlockUserAsync(userId, ownerId, kind, label, ct);

            throw new ConflictException("You already reported this.", Reported);
        }

        bool hidden = await HideIfEnoughAsync(kind, targetId, ct);

        if (request.block) await BlockUserAsync(userId, ownerId, kind, label, ct);

        int open = await _db.GigReports.CountAsync(
            row => row.Kind == kind && row.TargetId == targetId && row.ResolvedAt == null, ct);

        // The team's channel is the log, read by whoever watches it, and a
        // push to the accounts that look after the board. The push goes on
        // the first complaint about a thing and when the board takes it down
        // by itself, not on every one: ten complaints about the same listing
        // are one thing to look at.
        Log.Warning(
            "Gig board complaint {ReportId}: {Kind} {TargetId} of user {TargetUserId}, {Reason}; {Open} open about it{Hidden}",
            report.Id, kind, targetId, ownerId, reason, open, hidden ? ", now hidden until reviewed" : "");

        if (open == 1 || hidden) await TellAdminsAsync(kind, label, hidden, ct);

        return new GigReportAnswerDto(report.Id, request.block);
    }

    public async Task BlockAsync(int userId, GigBlockSaveDto request, CancellationToken ct)
    {
        var kind = ParseKind(request.kind);
        var (_, ownerId, label) = await ResolveAsync(userId, kind, request.id, request.slug, ct);

        if (ownerId == userId)
            throw new ValidationException("That one is yours.", ErrorCodes.GigSelf);

        await BlockUserAsync(userId, ownerId, kind, label, ct);
    }

    /// <summary>The people this account chose not to see, by the name it saw them under. Their ids stay on the server: a listing never told anybody who posted it.</summary>
    public async Task<GigBlockDto[]> BlocksAsync(int userId, CancellationToken ct)
        => await _db.GigBlocks
            .AsNoTracking()
            .Where(block => block.UserId == userId)
            .OrderByDescending(block => block.CreatedAt)
            .Select(block => new GigBlockDto(block.Id, block.Label ?? "", block.CreatedAt.ToString("O")))
            .ToArrayAsync(ct);

    public async Task UnblockAsync(int userId, int blockId, CancellationToken ct)
        => await _db.GigBlocks
            .Where(block => block.Id == blockId && block.UserId == userId)
            .ExecuteDeleteAsync(ct);

    private async Task BlockUserAsync(int userId, int otherUserId, GigReportKind kind, string label, CancellationToken ct)
    {
        if (await _db.GigBlocks.AnyAsync(
                block => block.UserId == userId && block.BlockedUserId == otherUserId && block.Kind == kind, ct))
            return;

        _db.GigBlocks.Add(new GigBlock
        {
            UserId = userId,
            BlockedUserId = otherUserId,
            Kind = kind,
            Label = label.Length > GigBlock.LabelMax ? label[..GigBlock.LabelMax] : label,
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error)
            when (error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Blocked twice at once: the first one is the block.
        }
    }

    /// <summary>The thing a complaint or a block is about, whose it is, and what the person saw it called — and only a thing this person has actually been shown. Anything else answers as not there, so neither a complaint nor a block can be used to learn what is behind an id.</summary>
    private async Task<(int TargetId, int OwnerId, string Label)> ResolveAsync(
        int userId, GigReportKind kind, int? id, string? slug, CancellationToken ct)
    {
        switch (kind)
        {
            case GigReportKind.Listing:
            {
                // By slug from the public page: twelve characters nobody can
                // guess, so holding one is having been shown the listing. By
                // id, a listing the board shows them, one they answered, or
                // one they already complained about and that has gone since.
                string? wanted = string.IsNullOrWhiteSpace(slug) ? null : slug.Trim();

                var onBoard = _db.GigListings
                    .ShownTo(_db, userId)
                    .Where(row => row.Status != GigStatus.Closed)
                    .Select(row => row.Id);

                var gig = await _db.GigListings
                    .AsNoTracking()
                    .Where(row => wanted != null
                        ? row.ShareSlug == wanted
                        : row.Id == id
                            && (onBoard.Contains(row.Id)
                                || row.Responses!.Any(reply => reply.UserId == userId)
                                || _db.GigReports.Any(report => report.ReporterUserId == userId
                                    && report.Kind == GigReportKind.Listing
                                    && report.TargetId == row.Id)))
                    .Select(row => new { row.Id, row.OwnerUserId, row.Venue })
                    .FirstOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Gig does not exist.", ErrorCodes.GigMissing);

                return (gig.Id, gig.OwnerUserId, gig.Venue);
            }

            case GigReportKind.Seeker:
            {
                // A card the board shows them, where its name is in plain
                // sight, or one they already complained about.
                var onBoard = _db.GigSeekers
                    .ShownTo(_db, userId)
                    .Where(row => row.IsActive)
                    .Select(row => row.Id);

                var seeker = await _db.GigSeekers
                    .AsNoTracking()
                    .Where(row => row.Id == id
                        && (onBoard.Contains(row.Id)
                            || _db.GigReports.Any(report => report.ReporterUserId == userId
                                && report.Kind == GigReportKind.Seeker
                                && report.TargetId == row.Id)))
                    .Select(row => new { row.Id, row.UserId, row.User!.FirstName, row.User.LastName })
                    .FirstOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Card does not exist.", ErrorCodes.GigCardMissing);

                return (seeker.Id, seeker.UserId, $"{seeker.FirstName} {seeker.LastName}".Trim());
            }

            default:
            {
                // A review is complained about by the person it is about: the
                // one it hurts, and the one shown its author's name already.
                var review = await _db.GigReviews
                    .AsNoTracking()
                    .Where(row => row.Id == id && row.TargetUserId == userId)
                    .Select(row => new { row.Id, row.AuthorUserId })
                    .FirstOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Review does not exist.", ErrorCodes.GigReviewMissing);

                var author = await _db.Users
                    .AsNoTracking()
                    .Where(user => user.Id == review.AuthorUserId)
                    .Select(user => (user.FirstName + " " + (user.LastName ?? "")).Trim())
                    .FirstOrDefaultAsync(ct);

                return (review.Id, review.AuthorUserId, author ?? "");
            }
        }
    }

    /// <summary>Takes a listing or a card off the board once enough people with a history have complained about it.</summary>
    private async Task<bool> HideIfEnoughAsync(GigReportKind kind, int targetId, CancellationToken ct)
    {
        if (_options.HideAfterReports <= 0 || kind == GigReportKind.Review) return false;

        // Only accounts that had been around when they complained, and never
        // a demonstration: an account costs one request to make, and three
        // made a minute ago are one person with three tabs open — still one
        // person a week later, when the same three accounts are old. Only
        // complaints nobody has dealt with yet: a listing the team put back
        // has been looked at.
        double days = Math.Max(0, _options.NewAccountDays);

        int voices = await _db.GigReports
            .Where(row => row.Kind == kind
                && row.TargetId == targetId
                && row.ResolvedAt == null
                && row.Reporter!.CreatedAt <= row.CreatedAt.AddDays(-days)
                && row.Reporter.DemoUntil == null)
            .Select(row => row.ReporterUserId)
            .Distinct()
            .CountAsync(ct);

        if (voices < _options.HideAfterReports) return false;

        var now = DateTime.UtcNow;

        int changed = kind == GigReportKind.Listing
            ? await _db.GigListings
                .Where(row => row.Id == targetId && row.HiddenAt == null)
                .ExecuteUpdateAsync(row => row.SetProperty(gig => gig.HiddenAt, now), ct)
            : await _db.GigSeekers
                .Where(row => row.Id == targetId && row.HiddenAt == null)
                .ExecuteUpdateAsync(row => row.SetProperty(seeker => seeker.HiddenAt, now), ct);

        return changed > 0;
    }

    private async Task TellAdminsAsync(GigReportKind kind, string label, bool hidden, CancellationToken ct)
    {
        foreach (int admin in _options.Admins)
        {
            try
            {
                await _push.NotifyAsync(
                    admin,
                    language => (language, hidden) switch
                    {
                        ("uk", true) => ("Біржа: знято скаргами", $"{Said(kind, "uk")} «{label}» — перевірте."),
                        ("uk", _) => ("Біржа: нова скарга", $"{Said(kind, "uk")} «{label}»."),
                        (_, true) => ("Биржа: снято жалобами", $"{Said(kind, "ru")} «{label}» — проверьте."),
                        _ => ("Биржа: новая жалоба", $"{Said(kind, "ru")} «{label}»."),
                    },
                    "/gigs",
                    ct);
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Could not tell admin {Admin} about a gig board complaint", admin);
            }
        }
    }

    private static string Said(GigReportKind kind, string language) => (kind, language) switch
    {
        (GigReportKind.Listing, "uk") => "Вакансія",
        (GigReportKind.Seeker, "uk") => "Анкета",
        (_, "uk") => "Відгук",
        (GigReportKind.Listing, _) => "Вакансия",
        (GigReportKind.Seeker, _) => "Анкета",
        _ => "Отзыв",
    };

    // ==== The team's hand ====

    public async Task<GigReportRowDto[]> ReportsAsync(int adminId, bool all, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        var rows = await _db.GigReports
            .AsNoTracking()
            .Where(row => all || row.ResolvedAt == null)
            .OrderByDescending(row => row.CreatedAt)
            .Take(200)
            .ToArrayAsync(ct);

        int[] listingIds = rows.Where(row => row.Kind == GigReportKind.Listing).Select(row => row.TargetId).Distinct().ToArray();
        int[] seekerIds = rows.Where(row => row.Kind == GigReportKind.Seeker).Select(row => row.TargetId).Distinct().ToArray();
        int[] reviewIds = rows.Where(row => row.Kind == GigReportKind.Review).Select(row => row.TargetId).Distinct().ToArray();
        int[] people = rows.SelectMany(row => new[] { row.TargetUserId, row.ReporterUserId }).Distinct().ToArray();

        var listings = await _db.GigListings.AsNoTracking()
            .Where(gig => listingIds.Contains(gig.Id))
            .ToDictionaryAsync(gig => gig.Id, ct);
        var seekers = await _db.GigSeekers.AsNoTracking()
            .Where(seeker => seekerIds.Contains(seeker.Id))
            .ToDictionaryAsync(seeker => seeker.Id, ct);
        var reviews = await _db.GigReviews.AsNoTracking()
            .Where(review => reviewIds.Contains(review.Id))
            .ToDictionaryAsync(review => review.Id, ct);
        var users = await _db.Users.AsNoTracking()
            .Where(user => people.Contains(user.Id))
            .Select(user => new { user.Id, user.CreatedAt, user.GigBannedAt, user.DemoUntil })
            .ToDictionaryAsync(user => user.Id, ct);

        var open = await _db.GigReports.AsNoTracking()
            .Where(row => row.ResolvedAt == null)
            .GroupBy(row => new { row.Kind, row.TargetId })
            .Select(group => new { group.Key.Kind, group.Key.TargetId, Count = group.Count() })
            .ToDictionaryAsync(entry => (entry.Kind, entry.TargetId), entry => entry.Count, ct);

        double days = Math.Max(0, _options.NewAccountDays);

        return rows.Select(row =>
        {
            bool banned = users.TryGetValue(row.TargetUserId, out var owner) && owner.GigBannedAt is not null;

            GigReportTargetDto? target = row.Kind switch
            {
                GigReportKind.Listing when listings.TryGetValue(row.TargetId, out var gig) => new GigReportTargetDto(
                    gig.Title, gig.Venue, gig.City, gig.Details, gig.ShareSlug, gig.HiddenAt is not null, banned),
                GigReportKind.Seeker when seekers.TryGetValue(row.TargetId, out var seeker) => new GigReportTargetDto(
                    null, null, seeker.City, seeker.About, null, seeker.HiddenAt is not null, banned),
                GigReportKind.Review when reviews.TryGetValue(row.TargetId, out var review) => new GigReportTargetDto(
                    null, null, null, review.Text, null, false, banned),
                _ => null,
            };

            bool reporterEstablished = users.TryGetValue(row.ReporterUserId, out var reporter)
                && reporter.CreatedAt <= row.CreatedAt.AddDays(-days)
                && reporter.DemoUntil is null;

            return new GigReportRowDto(
                row.Id,
                KindName(row.Kind),
                row.TargetId,
                row.TargetUserId,
                ReasonName(row.Reason),
                row.Text,
                row.ReporterUserId,
                reporterEstablished,
                row.CreatedAt.ToString("O"),
                row.ResolvedAt?.ToString("O"),
                target,
                open.GetValueOrDefault((row.Kind, row.TargetId)));
        }).ToArray();
    }

    public async Task ResolveAsync(int adminId, int reportId, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        int changed = await _db.GigReports
            .Where(row => row.Id == reportId && row.ResolvedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(report => report.ResolvedAt, DateTime.UtcNow), ct);

        if (changed == 0 && !await _db.GigReports.AnyAsync(row => row.Id == reportId, ct))
            throw new NotFoundException("Report does not exist.", ErrorCodes.GigReportMissing);
    }

    /// <summary>Takes a listing off the board and its public page, or puts it back. Either way somebody has now looked, and the complaints about it are dealt with.</summary>
    public async Task SetListingHiddenAsync(int adminId, int listingId, bool hidden, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        int changed = await _db.GigListings
            .Where(gig => gig.Id == listingId)
            .ExecuteUpdateAsync(row => row.SetProperty(gig => gig.HiddenAt, hidden ? DateTime.UtcNow : null), ct);

        if (changed == 0) throw new NotFoundException("Gig does not exist.", ErrorCodes.GigMissing);

        await ResolveAboutAsync(GigReportKind.Listing, listingId, ct);

        Log.Warning("Gig board: listing {ListingId} {Action} by admin {Admin}", listingId, hidden ? "hidden" : "restored", adminId);
    }

    public async Task SetSeekerHiddenAsync(int adminId, int seekerId, bool hidden, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        int changed = await _db.GigSeekers
            .Where(seeker => seeker.Id == seekerId)
            .ExecuteUpdateAsync(row => row.SetProperty(seeker => seeker.HiddenAt, hidden ? DateTime.UtcNow : null), ct);

        if (changed == 0) throw new NotFoundException("Card does not exist.", ErrorCodes.GigCardMissing);

        await ResolveAboutAsync(GigReportKind.Seeker, seekerId, ct);

        Log.Warning("Gig board: card {SeekerId} {Action} by admin {Admin}", seekerId, hidden ? "hidden" : "restored", adminId);
    }

    /// <summary>A review has no owner's switch to turn it off, so the team's answer to one is to remove it.</summary>
    public async Task DeleteReviewAsync(int adminId, int reviewId, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        int removed = await _db.GigReviews.Where(review => review.Id == reviewId).ExecuteDeleteAsync(ct);

        if (removed == 0) throw new NotFoundException("Review does not exist.", ErrorCodes.GigReviewMissing);

        await ResolveAboutAsync(GigReportKind.Review, reviewId, ct);

        Log.Warning("Gig board: review {ReviewId} removed by admin {Admin}", reviewId, adminId);
    }

    /// <summary>Closes the board to an account, or opens it again. Its listings and card leave the board with it and come back with it; nothing is deleted.</summary>
    public async Task SetBannedAsync(int adminId, int userId, bool banned, CancellationToken ct)
    {
        EnsureAdmin(adminId);

        if (banned && _options.IsAdmin(userId))
            throw new ValidationException("An admin cannot close the board to an admin.", ErrorCodes.GigBanAdmin);

        int changed = await _db.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(row => row.SetProperty(user => user.GigBannedAt, banned ? DateTime.UtcNow : null), ct);

        if (changed == 0) throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        if (banned)
        {
            await _db.GigReports
                .Where(row => row.TargetUserId == userId && row.ResolvedAt == null)
                .ExecuteUpdateAsync(row => row.SetProperty(report => report.ResolvedAt, DateTime.UtcNow), ct);
        }

        Log.Warning("Gig board: account {UserId} {Action} by admin {Admin}", userId, banned ? "closed off" : "let back", adminId);
    }

    private async Task ResolveAboutAsync(GigReportKind kind, int targetId, CancellationToken ct)
        => await _db.GigReports
            .Where(row => row.Kind == kind && row.TargetId == targetId && row.ResolvedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(report => report.ResolvedAt, DateTime.UtcNow), ct);

    /// <summary>Somebody not on the list is answered as if the route were not there at all: a 403 would say there is something here worth trying.</summary>
    private void EnsureAdmin(int userId)
    {
        if (!_options.IsAdmin(userId)) throw new NotFoundException("Not found.", ErrorCodes.RouteUnknown);
    }

    // ==== Wire names ====

    /// <summary>The code a second complaint about the same thing is refused with.</summary>
    public const string Reported = "gig.reported";

    /// <summary>The code an account the board is closed to is refused with.</summary>
    public const string Closed = "gig.closed";

    public static GigReportKind ParseKind(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "gig" or "listing" => GigReportKind.Listing,
        "seeker" or "card" => GigReportKind.Seeker,
        "review" => GigReportKind.Review,
        _ => throw new ValidationException("kind must be gig, seeker or review.", ErrorCodes.FieldChoice),
    };

    public static GigReportReason ParseReason(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "fraud" => GigReportReason.Fraud,
        "abuse" => GigReportReason.Abuse,
        "not-a-job" => GigReportReason.NotAJob,
        "other" => GigReportReason.Other,
        _ => throw new ValidationException("reason must be fraud, abuse, not-a-job or other.", ErrorCodes.FieldChoice),
    };

    private static string KindName(GigReportKind kind) => kind switch
    {
        GigReportKind.Listing => "gig",
        GigReportKind.Seeker => "seeker",
        _ => "review",
    };

    private static string ReasonName(GigReportReason reason) => reason switch
    {
        GigReportReason.Fraud => "fraud",
        GigReportReason.Abuse => "abuse",
        GigReportReason.NotAJob => "not-a-job",
        _ => "other",
    };
}
