using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>Money and hours attributed to one place of work inside a range, each figure rounded to the kopeck.</summary>
public sealed record PlaceTotal(
    int LocationId,
    string Name,
    string Colour,
    double Hours,
    /// <summary>Shifts, sales, tips, the period wage, overtime and premiums, less tip-out and deductions.</summary>
    decimal Earned,
    int DaysWorked,
    decimal Tips,
    decimal Sales,
    decimal TipOut,
    decimal Deductions,
    /// <summary>Everything the place produced per paid hour.</summary>
    decimal PerHour,
    /// <summary>Withheld at source by this place.</summary>
    decimal Tax,
    /// <summary>Earned less tax: what actually arrives.</summary>
    decimal Net,
    /// <summary>Holiday pay accrued here, owed later and never part of net.</summary>
    decimal Holiday,
    string Currency);

/// <summary>The range's money place by place: the one aggregate every other figure of a range is a sum of.</summary>
public static class PlaceTotals
{
    /// <summary>Worked hours and pay per place of work, the place that earned most first.</summary>
    /// <param name="around">The days the range's wages and overtime are settled over; the range alone where null.</param>
    /// <param name="today">The day a running month's wage is shared from; without it, between the worked shifts only.</param>
    public static PlaceTotal[] Of(
        Day[] days,
        Dictionary<int, Location> locations,
        Day[]? around = null,
        DateOnly? today = null)
    {
        // Tips and sales sit on the day, not on a shift, so a day split between
        // two places shares them out by the hours each place got. Anything else
        // would hand one location money the other earned.
        Dictionary<int, LocationAccumulator> totals = [];

        // The three figures that used to exist only in the headline. Without
        // them a place with a monthly salary reported no tax, no holiday
        // accrual and — the expensive one — an "expected" of zero, so a whole
        // unpaid wage never showed up as owed.
        Dictionary<int, decimal> periodPay = PeriodSalary.ByPlace(days, workedOnly: true, around, today);

        // Overtime is reckoned over whole weeks and reported only for the days
        // asked about, so a week straddling a month boundary reaches its
        // threshold instead of falling short in both months.
        var overtime = days.Length == 0
            ? []
            : OvertimeRule.ByPlace(
                around ?? days,
                locations,
                days.Min(day => day.Date),
                days.Max(day => day.Date));

        var premiums = PremiumRule.ByPlace(days, locations);

        foreach (Day day in days)
        {
            DaySplit split = DaySplit.Of(day, locations);
            DayShift[] worked = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();

            // The day's tips and sales as the day shows them, shared out to
            // the kopeck, so the places add up to the day and not to a kopeck
            // either side of it. Tip-out and deductions are each place's own
            // lines, the same ones the day adds up, so a range adds up to its
            // days.
            decimal tipsOfDay = Kopecks.Round(split.Tips);
            Dictionary<int, decimal> tipsHere = Kopecks.Apportion(
                tipsOfDay,
                split.Weight.Keys.ToDictionary(key => key, key => tipsOfDay * split.TipsShare(key)));
            decimal salesOfDay = (day.Sales ?? []).Sum(entry => Kopecks.Round(entry.Earned));
            Dictionary<int, decimal> salesHere = Kopecks.Apportion(
                salesOfDay,
                split.Weight.Keys.ToDictionary(key => key, key => salesOfDay * split.Share(key)));
            Dictionary<int, decimal> tipOutHere = split.TipOutByPlace(locations);
            Dictionary<int, decimal> deductionsHere = split.DeductionsByPlace(locations);

            foreach (int key in split.Weight.Keys)
            {
                DayShift[] here = worked
                    .Where(entry => (entry.Shift?.LocationId ?? 0) == key)
                    .ToArray();

                if (!totals.TryGetValue(key, out LocationAccumulator? bucket))
                {
                    Location? place = (day.Shifts ?? [])
                        .Where(entry => (entry.Shift?.LocationId ?? 0) == key)
                        .Select(entry => entry.Shift?.Location)
                        .FirstOrDefault(location => location is not null);

                    // The rules come from the map, not from the navigation
                    // property: a no-tracking read gives a fresh Location
                    // instance per day and only the map is authoritative.
                    locations.TryGetValue(key, out Location? rules);

                    bucket = new LocationAccumulator
                    {
                        Name = place?.Name ?? "No location",
                        Colour = place?.Colour ?? "#8D97A5",
                        Currency = rules?.Currency ?? string.Empty,
                        TaxPercent = rules?.TaxPercent ?? 0m,
                        TaxTips = rules?.TaxTips ?? false,
                        HolidayPercent = rules?.HolidayPercent ?? 0m,
                    };

                    totals[key] = bucket;
                }

                bucket.Hours += here.Sum(entry => entry.PaidDuration.TotalHours);
                // Each shift as the day shows it; the period wage, overtime and
                // premiums below are rounded per place the same way, so the
                // headline parts are sums of what the places hold.
                bucket.ShiftPay += here.Sum(entry => Kopecks.Round(entry.Pay));
                bucket.Tips += tipsHere[key];
                bucket.Sales += salesHere[key];
                bucket.TipOut += tipOutHere[key];
                bucket.Deductions += deductionsHere[key];
                if (here.Length > 0) bucket.Days += 1;
            }
        }

        // Added once at the end rather than per day: a weekly wage belongs to
        // its week, not to each day of it, and the overtime and premium figures
        // are already whole.
        foreach (var (key, amount) in periodPay)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(amount);

        foreach (var (key, pair) in overtime)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(pair.Extra);

        foreach (var (key, pair) in premiums)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(pair.Extra);

        return totals
            .Select(pair => Total(pair.Key, pair.Value))
            .OrderByDescending(total => total.Earned)
            .ToArray();
    }

    /// <summary>One place's figures, each rounded to the kopeck, with every total made of the rounded lines it is shown beside.</summary>
    // The place's earned is the sum of the lines the payslip check lists for
    // it, and the range's headline is the sum of the places, so nothing a
    // client adds up can come out a kopeck away from the total it is shown.
    private static PlaceTotal Total(int key, LocationAccumulator bucket)
    {
        decimal pay = Kopecks.Round(bucket.ShiftPay);
        decimal tips = Kopecks.Round(bucket.Tips);
        decimal sales = Kopecks.Round(bucket.Sales);
        decimal tipOut = Kopecks.Round(bucket.TipOut);
        decimal deductions = Kopecks.Round(bucket.Deductions);

        decimal earned = pay + tips + sales - tipOut - deductions;

        // Tax is charged on what the place declares. Tips are in or out
        // depending on the house rule, and tip-out is never taxed — that
        // money was handed on before it was ever income.
        decimal taxable = pay + sales + (bucket.TaxTips ? tips - tipOut : 0m);
        decimal tax = Kopecks.Round(Math.Max(0m, taxable) * bucket.TaxPercent / 100m);

        // Holiday accrues on the wage only, and is owed later: it is
        // reported beside the totals, never added to them.
        decimal holiday = Kopecks.Round(pay * bucket.HolidayPercent / 100m);

        return new PlaceTotal(
            key,
            bucket.Name,
            bucket.Colour,
            Math.Round(bucket.Hours, 2),
            earned,
            bucket.Days,
            tips,
            sales,
            tipOut,
            deductions,
            bucket.Hours == 0 ? 0m : Kopecks.Round(earned / (decimal)bucket.Hours),
            tax,
            earned - tax,
            holiday,
            bucket.Currency);
    }

    /// <summary>The bucket for a place, made if it is not there yet.</summary>
    private static LocationAccumulator Bucket(
        Dictionary<int, LocationAccumulator> totals,
        int key,
        Dictionary<int, Location> locations)
    {
        if (totals.TryGetValue(key, out LocationAccumulator? found)) return found;

        locations.TryGetValue(key, out Location? rules);

        LocationAccumulator made = new LocationAccumulator
        {
            Name = rules?.Name ?? "No location",
            Colour = rules?.Colour ?? "#8D97A5",
            Currency = rules?.Currency ?? string.Empty,
            TaxPercent = rules?.TaxPercent ?? 0m,
            TaxTips = rules?.TaxTips ?? false,
            HolidayPercent = rules?.HolidayPercent ?? 0m,
        };

        totals[key] = made;

        return made;
    }

    private sealed class LocationAccumulator
    {
        public string Name = string.Empty;
        public string Colour = string.Empty;
        public string Currency = string.Empty;
        public decimal TaxPercent;
        public bool TaxTips;
        public decimal HolidayPercent;
        public double Hours;
        public decimal ShiftPay;
        public decimal Tips;
        public decimal Sales;
        public decimal TipOut;
        public decimal Deductions;
        public int Days;
    }
}
