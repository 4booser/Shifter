using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>What a leave request has to satisfy before anybody is asked to answer it.</summary>
public static class LeaveRules
{
    /// <summary>The name a refusal to answer a closed request goes by, for the clients to translate it.</summary>
    public const string AnsweredCode = "leave.answered";

    /// <summary>The name a refusal to rewrite time off already taken goes by.</summary>
    public const string PastCode = "leave.past";

    /// <summary>What a refusal to rewrite time off already taken says.</summary>
    public const string PastMessage = "That time off is already over.";

    /// <summary>
    /// Whether the time off is behind everybody: its last day has gone. What
    /// was taken was taken, and neither a planner nor the person turns it
    /// into time off that never happened.
    /// </summary>
    public static bool Over(LeaveRequest request, DateOnly today) => request.To < today;

    /// <summary>The days as the person would say them in a message.</summary>
    public static string Span(LeaveRequest request)
        => request.From == request.To
            ? $"{request.From:dd.MM}"
            : $"{request.From:dd.MM}–{request.To:dd.MM}";

    /// <summary>Whether two requests cover any of the same days.</summary>
    public static bool Overlaps(LeaveRequest existing, DateOnly from, DateOnly to)
        => existing.From <= to && existing.To >= from;

    /// <summary>Whether an approved request should keep somebody off the rota on a day.</summary>
    public static bool Blocks(LeaveRequest request, DateOnly date)
        => request.Status == LeaveStatus.Approved && request.Covers(date);

    /// <summary>The reason, cleaned.</summary>
    public static string? CleanReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;

        string text = reason.Trim();

        return text.Length > LeaveRequest.ReasonMax ? text[..LeaveRequest.ReasonMax] : text;
    }
}
