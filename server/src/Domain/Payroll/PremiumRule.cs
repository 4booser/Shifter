using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>What the night and public-holiday rules add on top of the base rate.</summary>
public static class PremiumRule
{
    /// <summary>The night hours a place pays a premium for, and what the night and holiday rules add, per place across a range.</summary>
    /// <remarks>Each day's premium at each place is rounded to the kopeck on its own and the range adds those up, so a
    /// range is the sum of its days and a year the sum of its months, to the kopeck.</remarks>
    public static Dictionary<int, (double Night, decimal Extra)> ByPlace(
        Day[] days,
        Dictionary<int, Location> locations)
    {
        Dictionary<int, (double Night, decimal Extra)> byPlace = [];

        foreach (Day day in days)
        {
            foreach (var (key, (night, extra)) in OnDay(day, locations))
            {
                var (nightSoFar, extraSoFar) = byPlace.GetValueOrDefault(key);

                byPlace[key] = (nightSoFar + night, extraSoFar + Kopecks.Round(extra));
            }
        }

        return byPlace;
    }

    /// <summary>The day's premium, each place's to the kopeck, added up: the part of the day's earned the night and
    /// holiday rules make.</summary>
    /// <param name="worked">The shifts worked, or with false, what the shifts still planned would add once worked.</param>
    public static decimal Of(Day day, Dictionary<int, Location> locations, bool worked = true)
        => OnDay(day, locations, worked).Values.Sum(pair => Kopecks.Round(pair.Extra));

    /// <summary>One day's night hours and premium per place, not yet rounded.</summary>
    private static Dictionary<int, (double Night, decimal Extra)> OnDay(
        Day day,
        Dictionary<int, Location> locations,
        bool worked = true)
    {
        Dictionary<int, (double Night, decimal Extra)> byPlace = [];

        foreach (DayShift entry in (day.Shifts ?? []).Where(shift => shift.Worked == worked))
        {
            locations.TryGetValue(entry.Shift?.LocationId ?? 0, out Location? place);

            if (place is null) continue;

            (TimeOnly from, TimeOnly to) =
                entry.ActualStart is TimeOnly begin && entry.ActualEnd is TimeOnly finish
                    ? (begin, finish)
                    : (entry.StartTime, entry.EndTime);

            double night = PremiumCalculator.NightHours(from, to, place.NightFrom, place.NightTo);

            // The premium is paid on hours somebody is paid for. Counting
            // it on the raw clock paid the night rate through an unpaid
            // break — the two figures were measured from different bases.
            double clock = (entry.ActualStart is TimeOnly && entry.ActualEnd is TimeOnly
                ? PremiumCalculator.Span(from, to)
                : entry.Duration.TotalHours);

            double paidShare = clock <= 0 ? 0 : entry.PaidDuration.TotalHours / clock;

            double paid = entry.PaidDuration.TotalHours;

            night = Math.Min(night * paidShare, paid);

            // The holiday is judged on the same hours as the night window —
            // the recorded ones where both edges exist — and only the hours
            // that fall on the holiday day earn its rate. A shift ending at
            // midnight before a holiday has no minute on it.
            bool startDay = Holidays.IsPublicHoliday(place.HolidayCountry, day.Date);
            bool nextDay = Holidays.IsPublicHoliday(place.HolidayCountry, day.Date.AddDays(1));

            double holidayClock = startDay || nextDay
                ? PremiumCalculator.HolidayHours(from, to, startDay, nextDay)
                : 0;

            // A shift wholly on the holiday is paid it on every paid hour,
            // exactly; a part of one shares the unpaid break like the night.
            double holiday = holidayClock <= 0 ? 0
                : holidayClock >= Math.Round(clock, 4) ? paid
                : Math.Min(holidayClock * paidShare, paid);

            double nightOnHoliday = holiday > 0
                ? Math.Min(
                    PremiumCalculator.NightHoursOnHoliday(
                        from, to, place.NightFrom, place.NightTo, startDay, nextDay) * paidShare,
                    night)
                : 0;

            decimal earned = entry.SalaryPeriod == SalaryPeriod.Hour && paid > 0
                ? PremiumCalculator.Extra(
                    night,
                    holiday,
                    nightOnHoliday,
                    entry.SalaryAmount ?? 0m,
                    place.NightMultiplier,
                    place.PublicHolidayMultiplier)
                : 0m;

            int key = entry.Shift?.LocationId ?? 0;
            var (nightSoFar, extraSoFar) = byPlace.GetValueOrDefault(key);

            byPlace[key] = (
                nightSoFar + (place.NightMultiplier > 1m ? night : 0),
                extraSoFar + earned);
        }

        return byPlace;
    }
}
