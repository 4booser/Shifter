using System.ComponentModel.DataAnnotations.Schema;

namespace Shifter.Domain.Entities;

/// <summary>One shift placed on one day.</summary>
public sealed class DayShift
{
    public int Id { get; set; }

    public int DayId { get; set; }
    public Day? Day { get; set; }

    public int ShiftId { get; set; }
    public Shift? Shift { get; set; }

    // Copied from the template when the shift is placed.
    public SalaryPeriod SalaryPeriod { get; set; }
    public decimal? SalaryAmount { get; set; }
    public decimal? RevenuePercent { get; set; }
    public TipSource TipSource { get; set; }
    public decimal? TipPoolPercent { get; set; }

    /// <summary>What this shift took, entered after the fact — the only number in the pay that the template cannot know in…</summary>
    public decimal? Revenue { get; set; }

    /// <summary>How many people the shift served.</summary>
    public int? Guests { get; set; }

    /// <summary>Where in the venue it was worked.</summary>
    public ShiftZone Zone { get; set; } = ShiftZone.Unset;

    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public int BreakMinutes { get; set; }

    /// <summary>False means planned.</summary>
    public bool Worked { get; set; }

    /// <summary>Raised when this shift needs someone to take it.</summary>
    public bool NeedsCover { get; set; }

    /// <summary>Whether the crew sees this one.</summary>
    public bool? TeamVisible { get; set; }

    /// <summary>When the shift actually started, where that differs from the plan.</summary>
    public TimeOnly? ActualStart { get; set; }

    public TimeOnly? ActualEnd { get; set; }

    /// <summary>When the automatic close had its say here, whether it closed the shift or was told to leave it alone.</summary>
    public DateTime? AutoClosedAtUtc { get; set; }

    /// <summary>The clock this placement's hours are measured on: its date in its owner's zone, once somebody said
    /// which. Not stored — it is set by whoever reads the day, and a placement nobody set it on measures the wall.</summary>
    [NotMapped]
    public ShiftClock Clock => _clock;

    private ShiftClock _clock;

    /// <summary>Measures this placement on its date in <paramref name="zone"/> from now on.</summary>
    public DayShift On(DateOnly date, TimeZoneInfo? zone)
    {
        _clock = new ShiftClock(date, zone);

        return this;
    }

    /// <summary>The edges the hours run between: the recorded reality where both exist, the plan otherwise.</summary>
    [NotMapped]
    public (TimeOnly From, TimeOnly To) Edges =>
        ActualStart is TimeOnly begin && ActualEnd is TimeOnly finish
            ? (begin, finish)
            : (StartTime, EndTime);

    /// <summary>Wall-clock time between start and end, wrapping past midnight: what the clock on the wall shows, for
    /// putting the shift on a timeline. Never what is paid.</summary>
    [NotMapped]
    public TimeSpan WallDuration
    {
        get
        {
            (TimeOnly from, TimeOnly to) = Edges;

            TimeSpan span = to - from;

            return span < TimeSpan.Zero ? span + TimeSpan.FromDays(1) : span;
        }
    }

    /// <summary>Real time between start and end on the placement's <see cref="Clock"/>: the wall hours, except on the
    /// nights the clocks change, when a 22:00–06:00 shift lasts nine hours or seven. Everything paid or priced is
    /// measured on this.</summary>
    [NotMapped]
    public TimeSpan Duration
    {
        get
        {
            (TimeOnly from, TimeOnly to) = Edges;

            return Clock.Between(from, to);
        }
    }

    [NotMapped]
    public TimeSpan PaidDuration
    {
        get
        {
            TimeSpan paid = Duration - TimeSpan.FromMinutes(BreakMinutes);

            return paid < TimeSpan.Zero ? TimeSpan.Zero : paid;
        }
    }

    /// <summary>What this placement adds to its day.</summary>
    [NotMapped]
    public decimal BasePay => SalaryPeriod switch
    {
        // From the minutes rather than the hours: an hour is not a finite
        // binary fraction of most durations, and 9 h 22 min at 210 came out as
        // 1 967.00000000000070 by way of a double.
        SalaryPeriod.Hour => (SalaryAmount ?? 0m) * (decimal)PaidDuration.TotalMinutes / 60m,
        SalaryPeriod.Day => SalaryAmount ?? 0m,
        _ => 0m
    };

    /// <summary>The agreed share of what the shift took.</summary>
    [NotMapped]
    public decimal RevenuePay => (Revenue ?? 0m) * (RevenuePercent ?? 0m) / 100m;

    [NotMapped]
    public decimal Pay => BasePay + RevenuePay;

    [NotMapped]
    public bool IsPeriodSalary =>
        SalaryPeriod is SalaryPeriod.Week or SalaryPeriod.Month;

    /// <summary>The break this placement owes under its place's rule, on the hours it stands on now.</summary>
    // A floor, not an override: a template that already books a longer break
    // knows something the rule does not.
    public int BreakUnder(Location? place)
        => place is { AutoBreakAfterHours: > 0m }
            && place.AutoBreakMinutes > BreakMinutes
            && (decimal)Duration.TotalHours > place.AutoBreakAfterHours
                ? place.AutoBreakMinutes
                : BreakMinutes;

    /// <summary>The break this placement holds apart from what its place's rule put there.</summary>
    // The rule's minutes belong to the hours that earned them and go with
    // those hours. Anything else is somebody's: a paused clock, a break typed
    // in. A person who took exactly the rule's minutes on hours the rule
    // covers cannot be told apart from it, and reads as the rule.
    public int OwnBreak(Location? place)
        => place is { AutoBreakAfterHours: > 0m }
            && place.AutoBreakMinutes == BreakMinutes
            && (decimal)Duration.TotalHours > place.AutoBreakAfterHours
                ? 0
                : BreakMinutes;

    /// <summary>Takes the template's terms as they stand right now, at its hours for the date it lands on.</summary>
    public static DayShift From(Shift shift, bool worked, DateOnly? on = null)
    {
        (TimeOnly start, TimeOnly end) = on is DateOnly date
            ? shift.HoursOn(date)
            : (shift.StartTime, shift.EndTime);

        return new DayShift
        {
            ShiftId = shift.Id,
            Shift = shift,
            SalaryPeriod = shift.SalaryPeriod,
            SalaryAmount = shift.SalaryAmount,
            RevenuePercent = shift.RevenuePercent,
            TipSource = shift.TipSource,
            TipPoolPercent = shift.TipPoolPercent,
            StartTime = start,
            EndTime = end,
            BreakMinutes = (int)Math.Round(
                (shift.Duration - shift.PaidDuration).TotalMinutes),
            Worked = worked
        };
    }

    /// <summary>A template painted onto a date, the way a save would have placed it, at a moment in UTC, for a person
    /// whose clock is <paramref name="zone"/>.</summary>
    public static DayShift Painted(Shift shift, DateOnly date, DateTime utcNow, TimeZoneInfo zone)
    {
        DayShift placed = From(shift, PaintedWorked(shift, date, utcNow, zone), date);

        // The house rule, as on any save, or a past date painted in a stroke
        // would earn more than the same date filled in by hand.
        placed.BreakMinutes = placed.BreakUnder(shift.Location);

        return placed;
    }

    /// <summary>Whether a template painted onto a date counts as worked from the start.</summary>
    private static bool PaintedWorked(Shift shift, DateOnly date, DateTime utcNow, TimeZoneInfo zone)
    {
        // A date already behind us is almost certainly worked; one ahead is a
        // plan. The user can flip either in the panel.
        if (!shift.AutoClock) return date <= DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone));

        // On the automatic clock the close says when it counts, so a shift
        // painted on today stays a plan until it is over. Over is a moment,
        // read the way the close reads it: on the night the clocks go back the
        // wall shows 03:40 twice, and a shift ending at 03:30 is over only in
        // the second of them. Compared on the wall, the first already paid it.
        (TimeOnly start, TimeOnly end) = shift.HoursOn(date);

        return ShiftClock.Instant(ShiftWindow.Of(date, start, end).Closes, zone) <= utcNow;
    }
}
