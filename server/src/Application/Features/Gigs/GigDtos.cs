namespace Shifter.Application.Features.Gigs;

#pragma warning disable IDE1006 // wire names

public record GigSaveDto(
    string? venue,
    string? category,
    string? employment,
    string[]? photos,
    string? schedule,
    string? title,
    string? details,
    string? date,
    string? start,
    string? end,
    decimal pay_amount,
    string? pay_period,
    decimal? pay_percent,
    string? city,
    int slots,
    /// <summary>Somebody has not turned up and the shift starts today.</summary>
    bool urgent = false);

public record GigDto(
    int id,
    string venue,
    string category,
    string employment,
    string[] photos,
    string? schedule,
    string title,
    string? details,
    string date,
    string start,
    string end,
    decimal pay_amount,
    string pay_period,
    decimal? pay_percent,
    string city,
    int slots,
    string status,
    string created_at,
    double? employer_rating,
    int employer_count,
    int responses,
    bool is_mine,
    /// <summary>What the caller's own reply looks like, when they made one.</summary>
    GigMyResponseDto? my_response,
    /// <summary>The unguessable half of the share link.</summary>
    string? share_slug = null,
    /// <summary>What this shift is worth against the hours the caller already works.</summary>
    GigWorthDto? worth = null,
    /// <summary>Somebody has not turned up and the shift starts today.</summary>
    bool urgent = false,
    /// <summary>How many times the reader has worked for this employer.</summary>
    int worked_here = 0,
    /// <summary>What the reader last gave them, where they have rated them.</summary>
    int? my_rating = null,
    /// <summary>The venue's own history vouches for it: shifts that happened, and people who came back to say it went well.</summary>
    bool trusted = false,
    /// <summary>Where this person's contacts went, shown to the person whose contacts they are.</summary>
    string? contact_seen_at = null,
    string? contact_seen_last = null,
    /// <summary>Separate occasions, not page loads.</summary>
    int contact_seen_count = 0)
{
    /// <summary>Taken off the board by the team or by complaints; set on the owner's own copy only.</summary>
    public bool hidden { get; init; }
}

/// <summary>The offered rate and the caller's own, both per hour, and the gap between them as a percentage.</summary>
public record GigWorthDto(
    decimal offered_per_hour,
    decimal your_per_hour,
    /// <summary>Positive means better than the caller's usual hour.</summary>
    decimal difference_percent);

/// <summary>The caller's own reply, as their own screen needs to draw it: which stage it has reached, and — once both…</summary>
public record GigMyResponseDto(
    int id,
    bool accepted,
    string stage,
    string? venue_phone = null,
    string? venue_telegram = null);

/// <summary><paramref name="quiet"/> asks about the shift without handing anything over.</summary>
public record GigRespondDto(
    string? message,
    string? phone,
    string? telegram,
    bool quiet = false);

/// <summary>What the venue leaves when it picks somebody. Both may be absent.</summary>
public record GigAcceptDto(string? phone = null, string? telegram = null);

/// <summary>An owner's view of one reply: the person and what they chose to share.</summary>
public record GigResponseDto(
    int id,
    int user_id,
    string name,
    string? avatar_kind,
    string? avatar_data,
    string? message,
    /// <summary>Null until the person opened them — see GigResponse.Stage.</summary>
    string? phone,
    string? telegram,
    bool accepted,
    double? worker_rating,
    int worker_count,
    string created_at,
    /// <summary>quiet · direct · invited · open.</summary>
    string stage = "direct");

public record GigWithResponsesDto(GigDto gig, GigResponseDto[] replies);

public record SeekerSaveDto(
    string[]? categories,
    string? employment,
    string? city,
    string? about,
    string? availability,
    decimal? pay_amount,
    string? pay_period,
    string? phone,
    string? telegram,
    bool is_active);

public record SeekerDto(
    int id,
    int user_id,
    string name,
    string? avatar_kind,
    string? avatar_data,
    string[] categories,
    string employment,
    string city,
    string? about,
    string? availability,
    decimal? pay_amount,
    string? pay_period,
    /// <summary>Null on anybody's card but the reader's own: the board is a list of people, and how to reach one of them is asked for by card.</summary>
    string? phone,
    string? telegram,
    bool is_active,
    bool is_me,
    double? worker_rating,
    int worker_count,
    string updated_at,
    /// <summary>Off the board by the team's hand; set on the person's own card only.</summary>
    bool hidden = false);

/// <summary>How to reach the person on a card, for the one account that asked.</summary>
public record SeekerContactDto(string? phone, string? telegram);

public record ReviewSaveDto(int target_user_id, int rating, string[]? chips, string? text);

public record ReviewDto(
    int id,
    int author_user_id,
    string author_name,
    bool by_employer,
    int rating,
    string[] chips,
    string? text,
    string created_at);

/// <summary>A person's standing: as a worker and as an employer, separately.</summary>
public record ReputationDto(
    double? worker_rating,
    int worker_count,
    double? employer_rating,
    int employer_count,
    ReviewDto[] latest);

/// <summary>A review the caller still owes: who, for which shift, which hat they wear.</summary>
public record PendingReviewDto(
    int listing_id,
    string listing_title,
    string date,
    int target_user_id,
    string target_name,
    bool by_employer);

/// <summary>Somebody this venue has worked with before, worth calling directly.</summary>
public record KnownWorkerDto(
    int user_id,
    string name,
    string? avatar_kind,
    string? avatar_data,
    int times_worked,
    string last_worked,
    double? rating,
    int rating_count,
    string? phone,
    string? telegram);

public record InviteDto(int listing_id, int user_id);

// ==== Complaints and blocks ====

/// <summary>A complaint: what about (<paramref name="kind"/> gig, seeker or review, by <paramref name="id"/>, or a listing by the <paramref name="slug"/> of its public page), why, in a few words, and whether to stop seeing that person too.</summary>
public record GigReportSaveDto(
    string? kind,
    int? id,
    string? slug,
    string? reason,
    string? text,
    bool block = false);

public record GigReportAnswerDto(int id, bool blocked);

/// <summary>Whom to stop seeing, named by something of theirs the caller has seen.</summary>
public record GigBlockSaveDto(string? kind, int? id, string? slug);

/// <summary>One person the caller chose not to see, by the name they saw them under.</summary>
public record GigBlockDto(int id, string label, string created_at);

/// <summary>One complaint as the team reads it.</summary>
public record GigReportRowDto(
    int id,
    string kind,
    int target_id,
    int target_user_id,
    string reason,
    string? text,
    int reporter_user_id,
    /// <summary>Old enough, and not a demonstration: the kind of account whose complaint counts on its own.</summary>
    bool reporter_established,
    string created_at,
    string? resolved_at,
    /// <summary>Null when the thing is gone.</summary>
    GigReportTargetDto? target,
    /// <summary>Complaints about the same thing nobody has dealt with yet.</summary>
    int open_on_target);

public record GigReportTargetDto(
    string? title,
    string? venue,
    string? city,
    string? text,
    string? slug,
    bool hidden,
    bool owner_banned);
