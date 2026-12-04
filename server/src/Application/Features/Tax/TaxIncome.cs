using Shifter.Application.Features.Money;
using Shifter.Application.Features.Papers;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

namespace Shifter.Application.Features.Tax;

/// <summary>A year's income in one currency, made of money in several, and what could not be counted in it.</summary>
/// <param name="Amount">Everything that could be converted, in the target currency.</param>
/// <param name="Currency">The currency the income is in.</param>
/// <param name="Currencies">Every currency the money came in, the target among them where it did.</param>
/// <param name="Unconverted">Currencies with no rate to convert them by: their money is left out of the amount, and
/// said to be.</param>
public sealed record TaxIncome(decimal Amount, string Currency, string[] Currencies, string[] Unconverted)
{
    /// <summary>The rates to the hryvnia on each day they are needed, as RateService reads them.</summary>
    public sealed class Rates : Dictionary<DateOnly, IReadOnlyDictionary<string, (decimal Rate, DateOnly On)>>
    {
        public IReadOnlyDictionary<string, (decimal Rate, DateOnly On)> On(DateOnly day)
            => TryGetValue(day, out var found) ? found : new Dictionary<string, (decimal, DateOnly)>();
    }

    /// <summary>A payment's currency: its own; for one from a place with no currency, the hryvnia, as that place's earnings…</summary>
    /// <remarks>A payment carries its place's currency, so one from a place with none set is that place's money, which
    /// the earnings count in hryvnia: read in the currency asked for instead, the card changed tenfold between the two
    /// bases of the same work.</remarks>
    public static string CurrencyOf(Payout payout, string target)
    {
        var code = NbuRateClient.Code(payout.Currency);

        if (code.Length > 0) return code;

        return payout.LocationId is null ? target : "UAH";
    }

    /// <summary>The month's figure is converted on its last day, or today while the month is still running.</summary>
    public static DateOnly RateDay(string month, DateOnly today)
    {
        var first = DateOnly.ParseExact($"{month}-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var last = first.AddMonths(1).AddDays(-1);

        return last < today ? last : today;
    }

    /// <summary>Money received, each payment at the rate of the day it arrived.</summary>
    /// <remarks>The rate recorded on the payment is the one used for its currency; the target's own rate, where it is
    /// not the hryvnia, comes from the same day. A payment that cannot be converted is not added in as though it were
    /// the target's money: its currency is named instead.</remarks>
    public static TaxIncome Paid(IEnumerable<Payout> payouts, string target, Rates rates)
    {
        decimal total = 0m;
        SortedSet<string> currencies = new(StringComparer.Ordinal);
        SortedSet<string> unconverted = new(StringComparer.Ordinal);

        foreach (var payout in payouts)
        {
            var code = CurrencyOf(payout, target);

            currencies.Add(code);

            if (code == target)
            {
                total += payout.Amount;
                continue;
            }

            Dictionary<string, (decimal Rate, DateOnly On)> day = new(rates.On(payout.ReceivedOn));

            if (payout.RateToBase is decimal recorded && payout.RateOn is DateOnly recordedOn)
                day[code] = (recorded, recordedOn);

            if (RateService.Convert(payout.Amount, code, target, day) is decimal converted)
                total += converted;
            else
                unconverted.Add(code);
        }

        return new TaxIncome(Kopecks.Round(total), target, [.. currencies], [.. unconverted]);
    }

    /// <summary>What the shifts came to, each month and currency converted at the rate of the month's last day.</summary>
    public static TaxIncome Earned(IEnumerable<EarnedByCurrency.Line> lines, string target, DateOnly today, Rates rates)
    {
        decimal total = 0m;
        SortedSet<string> currencies = new(StringComparer.Ordinal);
        SortedSet<string> unconverted = new(StringComparer.Ordinal);

        foreach (var line in lines)
        {
            currencies.Add(line.Currency);

            if (line.Currency == target)
            {
                total += line.Earned;
                continue;
            }

            if (RateService.Convert(line.Earned, line.Currency, target, rates.On(RateDay(line.Month, today))) is decimal converted)
                total += converted;
            else
                unconverted.Add(line.Currency);
        }

        return new TaxIncome(Kopecks.Round(total), target, [.. currencies], [.. unconverted]);
    }
}
