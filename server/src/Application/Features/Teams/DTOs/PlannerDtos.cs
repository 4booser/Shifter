namespace Shifter.Application.Features.Teams.DTOs;

/// <summary>One cell of the board, as both sides read it.</summary>
public record AssignmentDto(
    int id,
    int user_id,
    string user_name,
    string date,
    string title,
    string start,
    string end,
    string? note,
    /// <summary>draft, published, accepted or declined.</summary>
    string status,
    /// <summary>The station this cell covers: "bar", "kitchen", "floor", "host", "support", "manager", or "" where nobody…</summary>
    string role = ""
    );

public record AssignmentSaveDto(
    int user_id,
    string date,
    string title,
    string start,
    string end,
    string? note,
    /// <summary>Defaulted so a client written before roles existed keeps drafting rather than silently clearing the station…</summary>
    string? role = null
    );

/// <summary>One day's coverage, station by station.</summary>
public record CoverageDayDto(string date, CoverageRoleDto[] roles, int unset);

public record CoverageRoleDto(string role, int count);

public record PlannerMemberDto(
    int user_id,
    string display_name,
    string colour,
    bool is_owner,
    bool is_manager
    );

/// <summary>The manager's read: everyone, and every assignment in range.</summary>
public record PlannerBoardDto(
    PlannerMemberDto[] members,
    AssignmentDto[] assignments,
    /// <summary>Whether the caller may write to the board.</summary>
    bool can_plan,
    /// <summary>Whether the caller may hand the board to others (owner).</summary>
    bool can_grant,
    /// <summary>Days the crew has blocked inside the window.</summary>
    AvailabilityDto[] blocked,
    /// <summary>Station counts per day across the window.</summary>
    CoverageDayDto[] coverage
    );

public record PublishResultDto(int published, int people);

public record CopyWeekResultDto(int copied);

/// <summary>A day somebody has blocked, as the board and the crew see it.</summary>
public record AvailabilityDto(int user_id, string date, string? reason, bool mine);

public record AvailabilitySaveDto(string? date, string? reason);

public record AcceptAssignmentDto(int template_id);

/// <summary>One request for time off.</summary>
public record LeaveDto(
    int id,
    int user_id,
    string user_name,
    string from,
    string to,
    int days,
    string? reason,
    /// <summary>pending, approved, declined, revoked (approved, then taken back by whoever plans) or withdrawn (approved, then given up by the person).</summary>
    string status,
    string? decided_by,
    string? decided_on,
    string? decision_note,
    /// <summary>Whether this is the caller's own request.</summary>
    bool mine,
    /// <summary>Whether the caller can answer it.</summary>
    bool can_decide,
    /// <summary>Whether the caller can take back an approval already given: somebody who plans, on a colleague's approved request.</summary>
    bool can_revoke = false,
    /// <summary>Whether the caller can take their own request back: deleted while it waits, marked withdrawn once approved.</summary>
    bool can_withdraw = false);

public record LeaveSaveDto(string? from, string? to, string? reason);

public record LeaveDecisionDto(bool approve, string? note);

/// <summary>Taking back an approval. The reason is required: the person is told it.</summary>
public record LeaveRevokeDto(string? note);

/// <summary>One slot to hand out: this shift, on this day, to this many people.</summary>
public record FillSlotDto(
    string date,
    string title,
    string start,
    string end,
    string? role,
    int count);

/// <summary>What the fill did and, more usefully, what it could not do.</summary>
public record FillResultDto(AssignmentDto[] placed, int wanted, string? shortfall);
