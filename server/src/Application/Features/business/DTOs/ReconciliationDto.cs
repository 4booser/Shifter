using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.business.DTOs;

/// <summary>One pay period at one place: what the calendar says it earned, what actually arrived, and where that leaves…</summary>
public record PayPeriodDto(
    int location_id,
    string location_name,
    string colour,
    DateOnly period_from,
    DateOnly period_to,
    /// <summary>When the money is due, from the place's own pay day.</summary>
    DateOnly due_on,
    /// <summary>Take-home for the period: earned less tax withheld.</summary>
    decimal expected,
    decimal paid,
    /// <summary>paid minus expected; negative is a shortfall.</summary>
    decimal difference,
    double hours,
    /// <summary>open, due, overdue, partial, paid, short or over.</summary>
    string status,
    /// <summary>Days past the due date with nothing recorded; 0 otherwise.</summary>
    int days_late,
    /// <summary>Which payment this is: "all" where a place settles everything at once, or "wage" and "commission" where the…</summary>
    string stream = "all",
    /// <summary>Set where this shortfall has been closed: "paid" if the money arrived off the books, "written-off" if it…</summary>
    string? settled = null,
    string? settled_note = null,
    /// <summary>How much of what arrived was an advance.</summary>
    decimal paid_advance = 0m,
    /// <summary>What the place pays in, as its ISO code; empty where it has none set, which is the app's own currency.</summary>
    string currency = "");

/// <summary>A place that has come up short more than once.</summary>
public record ShortfallDto(
    int location_id,
    string location_name,
    /// <summary>Consecutive periods short, most recent first.</summary>
    int periods,
    /// <summary>How much is missing, as a positive amount.</summary>
    decimal total_short,
    DateOnly since,
    /// <summary>Which payment is short.</summary>
    string stream = "all",
    /// <summary>"short" where money arrived and fell short; "unpaid" where nothing at all arrived for the whole run, from a…</summary>
    string kind = "short");

/// <summary>A place owing for periods running that nothing has ever been recorded from: no evidence of underpayment, only…</summary>
public record UnrecordedDto(
    int location_id,
    string location_name,
    /// <summary>Consecutive finished periods with nothing recorded.</summary>
    int periods,
    DateOnly since,
    string stream = "all");

public record ReconciliationDto(
    PayPeriodDto[] periods,
    ShortfallDto[] shortfalls,
    /// <summary>Everything still owed across every place.</summary>
    decimal awaited,
    /// <summary>Owed and past its due date.</summary>
    decimal overdue,
    /// <summary>Places whose payments are not being recorded, so whether they pay short cannot be told yet.</summary>
    UnrecordedDto[] unrecorded);

/// <summary>The one rule for "when does money land next": the earliest unsettled period with something owed, due today or…</summary>
public static class NextPayout
{
    /// <summary>Everything landing on the nearest payday, a sum per currency: złoty and hryvnia due on one day are two sums, never one.</summary>
    public static NextPayoutDto? From(ReconciliationDto schedule, DateOnly today)
    {
        var queue = schedule.periods
            .Where(row => row.settled is null && row.due_on >= today && row.expected > 0m)
            .OrderBy(row => row.due_on)
            .ToArray();

        if (queue.Length == 0) return null;

        var day = queue[0].due_on;
        var landing = queue.Where(row => row.due_on == day).ToArray();
        var names = landing.Select(row => row.location_name).Distinct().ToArray();

        return new NextPayoutDto(
            day,
            landing
                .GroupBy(row => Shifter.Domain.Payroll.Currencies.Code(row.currency))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new CurrencyAmount(group.Key, group.Sum(row => row.expected)))
                .ToArray(),
            landing.Length,
            names.Length == 1 ? names[0] : string.Join(" + ", names));
    }
}

/// <summary>The nearest payday as one answer: the day, and all of it, a sum per currency.</summary>
public sealed record NextPayoutDto(
    DateOnly due_on,
    /// <summary>What lands, by the ISO code it is paid in; empty is the app's own currency.</summary>
    CurrencyAmount[] amounts,
    int payments,
    string location_name)
{
    /// <summary>Whether anything at all is owed.</summary>
    public bool owed => amounts.Any(amount => amount.Amount > 0m);
}
