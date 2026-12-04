namespace Shifter.Domain.Entities;

/// <summary>Where a leave request stands.</summary>
public enum LeaveStatus
{
    Pending = 0,
    Approved = 1,
    Declined = 2,

    /// <summary>Approved, then taken back by whoever plans, with a reason. The row stays so the decision and its reversal can both be read.</summary>
    Revoked = 3,

    /// <summary>Approved, then given up by the person who asked. Kept so the planner sees the holiday is off rather than finding it gone.</summary>
    Withdrawn = 4,
}

/// <summary>"I want these two weeks off." Deliberately not the same thing as blocking a day.</summary>
public sealed class LeaveRequest
{
    public const int ReasonMax = 200;

    /// <summary>Long enough for a season, short enough that a typo in the year cannot block a person out of the rota for a…</summary>
    public const int MaxDays = 120;

    public int Id { get; set; }

    public int TeamId { get; set; }
    public Team? Team { get; set; }

    /// <summary>Who is asking.</summary>
    public int UserId { get; set; }
    public User? User { get; set; }

    public required DateOnly From { get; set; }
    public required DateOnly To { get; set; }

    /// <summary>Optional: "свадьба", "экзамены". Visible to whoever decides.</summary>
    public string? Reason { get; set; }

    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;

    /// <summary>Who answered, and what they said.</summary>
    public int? DecidedByUserId { get; set; }

    /// <summary>Nullable and forgotten rather than cascaded: a manager leaving must not take everybody's approved holidays…</summary>
    public User? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Whether this request covers a given day.</summary>
    public bool Covers(DateOnly date) => date >= From && date <= To;

    public int Days => To.DayNumber - From.DayNumber + 1;
}
