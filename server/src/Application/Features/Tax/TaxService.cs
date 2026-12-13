using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Money;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Tax;

/// <summary>What a person's own year adds up to under the tax arrangement they keep in <see cref="TaxProfiles"/>.</summary>
public sealed class TaxService
{
    private readonly TaxProfiles _profiles;
    private readonly IShifterQuery _query;

    /// <summary>Optional: without it money in another currency than the one asked for is named as unconverted.</summary>
    private readonly RateService? _rates;

    public TaxService(TaxProfiles profiles, IShifterQuery query, RateService? rates = null)
    {
        _profiles = profiles;
        _query = query;
        _rates = rates;
    }

    public sealed record Reading(TaxProfile Profile, TaxYear.Reading Figures, bool Fell, TaxIncome Income);

    /// <summary>The year read against the profile, in the currency asked for.</summary>
    /// <param name="baseCurrency">The currency to count the income in; the hryvnia when none is given. A ceiling has
    /// no currency of its own, so it is read in this one.</param>
    public async Task<Reading?> ReadAsync(
        int userId, int year, DateOnly today, CancellationToken ct, string? baseCurrency = null)
    {
        var profile = await _profiles.GetAsync(userId, year, ct);

        if (profile is null) return null;

        var target = string.IsNullOrWhiteSpace(baseCurrency) ? "UAH" : NbuRateClient.Normalise(baseCurrency);

        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);

        TaxIncome? income = null;

        if (profile.Basis == "paid")
        {
            // The day the money arrived, not the period it was for: a ceiling
            // counts what landed in the year, and January's wage paid in
            // February belongs to February.
            var payouts = await _query.GetPayoutsReceivedAsync(userId, from, to, ct);

            // Each payment in its own currency, at the rate of the day it
            // arrived. Added up as they were, 240 złoty and 16 000 tenge made
            // 16 240 of whatever the card showed, and the tax and the share of
            // the ceiling were worked out from that.
            if (payouts.Length > 0)
            {
                var needed = payouts
                    .Where(payout => TaxIncome.CurrencyOf(payout, target) != target
                        && (target != "UAH" || payout.RateToBase is null))
                    .GroupBy(payout => payout.ReceivedOn)
                    .ToDictionary(
                        group => group.Key,
                        group => group.Select(payout => TaxIncome.CurrencyOf(payout, target)).Append(target));

                income = TaxIncome.Paid(payouts, target, await RatesAsync(needed, ct));
            }
        }

        // They asked for money received and have recorded none.
        var fell = profile.Basis == "paid" && income is null;

        income ??= await EarnedAsync(userId, from, to, today, target, ct);

        var figures = TaxYear.Read(profile, income.Amount, today);

        // Part of the money could not be counted, so the share of the ceiling
        // and the day it is reached would be read off a figure known to be short.
        if (income.Unconverted.Length > 0)
            figures = figures with { LimitUsed = null, LimitOn = null };

        return new Reading(profile, figures, fell, income);
    }

    /// <summary>The rates on each day that needs one, for the codes it needs.</summary>
    private async Task<TaxIncome.Rates> RatesAsync(
        Dictionary<DateOnly, IEnumerable<string>> needed, CancellationToken ct)
    {
        TaxIncome.Rates rates = new();

        if (_rates is null) return rates;

        // A year of weekly payments is fifty days to look up. The bank is
        // asked for as long as one lookup may wait on it, and after that only
        // the rates already kept are read: a day with none is named as
        // unconverted rather than the card taking minutes to open.
        var watch = System.Diagnostics.Stopwatch.StartNew();

        foreach (var (day, codes) in needed.OrderBy(entry => entry.Key))
            rates[day] = await _rates.OnAsync(codes, day, ct, askBank: watch.Elapsed < RateService.Budget);

        return rates;
    }

    /// <summary>What the year came to, in the currency asked for: the calendar's earned, month by month.</summary>
    // The same figure the calendar, the income statement and the accountant's
    // CSV show for each month: shifts with their premiums, overtime, sales,
    // tips and the share of weekly and monthly wages, less tip-out and
    // deductions. Tip-out was handed on and deductions were kept back before
    // the money was ever the person's, so neither is income to be taxed.
    private async Task<TaxIncome> EarnedAsync(
        int userId, DateOnly from, DateOnly to, DateOnly today, string target, CancellationToken ct)
    {
        // The days around the year as well, because a weekly wage's period
        // can straddle the turn of the year and its share of the days inside
        // the year can only be worked out from the whole week.
        var (contextFrom, contextTo) = PeriodSalary.ContextOf(from, to);

        var days = await _query.GetDaysInRangeAsync(userId, contextFrom, contextTo, ct);

        var places = (await _query.GetLocationsAsync(userId, true, ct)).ToDictionary(place => place.Id);

        // Month by month and place by place, each in its own currency, so a
        // month abroad is converted at that month's rate.
        var lines = Earnings.ByMonth(days, places, from, to, today);

        var needed = lines
            .Where(line => line.Currency != target)
            .GroupBy(line => TaxIncome.RateDay(line.Month, today))
            .ToDictionary(group => group.Key, group => group.Select(line => line.Currency).Append(target));

        return TaxIncome.Earned(lines, target, today, await RatesAsync(needed, ct));
    }
}
