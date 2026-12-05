namespace Shifter.Application.Features.Brief;

/// <summary>Everything the brief is allowed to know, already computed by us.</summary>
public sealed record BriefFacts(
    string Date,
    string Weekday,
    /// <summary>Today's shift, or null on a day off.</summary>
    string? ShiftName,
    string? ShiftFrom,
    string? ShiftTo,
    decimal MonthEarned,
    int MonthShifts,
    double MonthHours,
    decimal? Goal,
    /// <summary>0..1 of the goal, null when there is no goal.</summary>
    double? GoalProgress,
    decimal ProjectedMonth,
    int StreakDays,
    decimal BestDayAmount,
    string? BestDayDate,
    decimal TipsShare,
    /// <summary>Days until the next payday, null when nothing is scheduled.</summary>
    int? DaysToPayday,
    /// <summary>What lands on the next payday, a sum per currency.</summary>
    Shifter.Application.Common.Text.CurrencyAmount[]? PaydayAmounts,
    string[] Highlights,
    /// <summary>The month's money by the currency it was paid in: one line where it was all in one, and then MonthEarned is that line.</summary>
    Shifter.Application.Common.Text.CurrencyAmount[]? MonthByCurrency = null,
    /// <summary>The currencies of the places the month's shifts still planned belong to; empty is the app's own.</summary>
    string[]? PlannedCurrencies = null);
