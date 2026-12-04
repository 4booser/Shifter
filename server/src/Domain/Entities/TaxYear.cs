namespace Shifter.Domain.Entities;

/// <summary>The arithmetic on a tax profile: what has come in, what that costs by the person's own figures, and when…</summary>
public static class TaxYear
{
    public sealed record Reading(
        decimal Income,
        /// <summary>Tax by the rate they entered. Null where they entered none.</summary>
        decimal? OnIncome,
        /// <summary>Flat charges for the months elapsed. Null where there are none.</summary>
        decimal? Flat,
        decimal? Social,
        decimal Total,
        /// <summary>Share of their stated ceiling used, 0..1. Null without one.</summary>
        decimal? LimitUsed,
        /// <summary>Roughly when the ceiling is reached at the pace so far.</summary>
        DateOnly? LimitOn);

    /// <summary>Below this many days of the year, a pace is not a pace.</summary>
    public const int PaceDays = 45;

    public static Reading Read(TaxProfile profile, decimal income, DateOnly today)
    {
        // The income is shown, and the tax is a share of the income shown.
        income = Kopecks.Round(income);

        // Months already begun, because a flat charge for March is owed in
        // March and not at the end of it.
        var months = profile.Year < today.Year ? 12
            : profile.Year > today.Year ? 0
            : today.Month;

        var onIncome = profile.Percent is decimal percent
            ? Kopecks.Round(income * percent / 100m)
            : (decimal?)null;

        var flat = profile.FixedMonthly is decimal fixedMonthly
            ? Kopecks.Round(fixedMonthly * months)
            : (decimal?)null;

        var social = profile.SocialMonthly is decimal socialMonthly
            ? Kopecks.Round(socialMonthly * months)
            : (decimal?)null;

        var used = profile.AnnualLimit is decimal limit && limit > 0m
            ? Math.Round(income / limit, 4)
            : (decimal?)null;

        return new Reading(
            income,
            onIncome,
            flat,
            social,
            (onIncome ?? 0m) + (flat ?? 0m) + (social ?? 0m),
            used,
            Crossing(profile, income, today));
    }

    /// <summary>When the ceiling is reached if the year carries on as it has.</summary>
    private static DateOnly? Crossing(TaxProfile profile, decimal income, DateOnly today)
    {
        if (profile.AnnualLimit is not decimal limit || limit <= 0m) return null;
        if (income <= 0m) return null;
        if (profile.Year != today.Year) return null;

        var start = new DateOnly(profile.Year, 1, 1);
        var elapsed = today.DayNumber - start.DayNumber + 1;

        if (elapsed < PaceDays) return null;

        var perDay = income / elapsed;

        if (perDay <= 0m) return null;

        var needed = (limit - income) / perDay;

        if (needed < 0m) return today;

        // Past the end of the year is no answer, and a small income against a
        // large ceiling is thousands of years away: further than a date goes.
        var left = new DateOnly(profile.Year, 12, 31).DayNumber - today.DayNumber;

        if (needed > left) return null;

        return today.AddDays((int)Math.Ceiling(needed));
    }
}
