namespace Shifter.Application.Features.business.DTOs;

/// <summary>A run of months, each with the totals the calendar shows for it, and the days of the run in brief.</summary>
/// <remarks>Statistics used to read each month as a range of its own, and the run once more as full days, only to add
/// up a few numbers; this is the same arithmetic done where the days already are.</remarks>
public record MonthlyDto(MonthTotalDto[] months, DayEarnedDto[] days);

/// <summary>One month exactly as <c>/days</c> answers for it: the same figures under the same names.</summary>
/// <param name="month">"yyyy-MM".</param>
/// <param name="from">The first day counted: the first of the month, or where the run begins.</param>
/// <param name="to">The last day counted: the month's last, or where the run ends.</param>
public record MonthTotalDto(
    string month,
    DateOnly from,
    DateOnly to,
    double hours,
    double planned_hours,
    decimal shifts_earned,
    decimal sales_earned,
    decimal tips_earned,
    decimal period_earned,
    decimal overtime_earned,
    decimal premium_earned,
    decimal total_earned,
    decimal planned_earned,
    int days_worked);

/// <summary>A day's money and nothing else, as the days of <c>/days</c> over the same run carry it.</summary>
/// <param name="earned">The day's own money.</param>
/// <param name="overtime">Its part of the overtime of the run.</param>
/// <param name="salary">Its share of its weekly and monthly wages.</param>
public record DayEarnedDto(DateOnly date, decimal earned, decimal overtime, decimal salary);

/// <summary>The figures the badges are measured against, worked out from every day the account has.</summary>
/// <remarks>Badges are computed, never stored: the calendar is the source of truth, and the figures are counted here
/// so that a check costs a few numbers rather than the whole history sent to the browser.</remarks>
/// <param name="earned">Every day's money with its part of the overtime and the wages, as all of time adds up.</param>
/// <param name="tips">Tips as typed, and the cash part of them again: the figure the badge has always counted.</param>
/// <param name="longest_day">Paid hours on the heaviest single day.</param>
/// <param name="heaviest_month">Paid hours in the heaviest calendar month.</param>
/// <param name="night_shifts">Worked shifts starting from 20:00 to before 04:00.</param>
/// <param name="early_shifts">Worked shifts starting from 04:00 to before 07:00.</param>
/// <param name="weekdays_covered">How many of the seven weekdays have ever been worked.</param>
/// <param name="fullest_week">Most days worked inside one Monday-to-Sunday week.</param>
public record BadgeFiguresDto(
    int shifts,
    decimal earned,
    decimal tips,
    int sales_units,
    int longest_streak,
    double longest_day,
    double heaviest_month,
    int night_shifts,
    int early_shifts,
    int weekdays_covered,
    int fullest_week);
