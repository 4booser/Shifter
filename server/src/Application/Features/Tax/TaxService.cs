using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Money;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Tax;

/// <summary>The person's own tax arrangement, and what their own year adds up to under it.</summary>
public sealed class TaxService
{
    private readonly ShifterDbContext _db;
    private readonly IShifterQuery _query;

    /// <summary>Optional: without it money in another currency than the one asked for is named as unconverted.</summary>
    private readonly RateService? _rates;

    public TaxService(ShifterDbContext db, IShifterQuery query, RateService? rates = null)
    {
        _db = db;
        _query = query;
        _rates = rates;
    }

    public async Task<TaxProfile?> GetAsync(int userId, int year, CancellationToken ct)
        => await _db.TaxProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.UserId == userId && row.Year == year, ct);

    public sealed record SaveDto(
        string name,
        int year,
        decimal? percent,
        decimal? fixed_monthly,
        decimal? social_monthly,
        decimal? annual_limit,
        string? basis);

    public async Task<TaxProfile> SaveAsync(int userId, SaveDto request, CancellationToken ct)
    {
        var name = (request.name ?? string.Empty).Trim();

        if (name.Length is 0 or > TaxProfile.NameMax)
            throw new ValidationException("Give the arrangement a name.");

        if (request.year is < 2000 or > 2100)
            throw new ValidationException("That is not a year.");

        // A negative rate or a negative ceiling is somebody's typo, and a typo
        // here produces a confident wrong figure about what they owe.
        if (request.percent is < 0m or > 100m)
            throw new ValidationException("A rate is between 0 and 100 per cent.");

        if (request.fixed_monthly < 0m || request.social_monthly < 0m || request.annual_limit < 0m)
            throw new ValidationException("These cannot be negative.");

        var profile = await _db.TaxProfiles
            .FirstOrDefaultAsync(row => row.UserId == userId && row.Year == request.year, ct);

        if (profile is null)
        {
            profile = new TaxProfile { UserId = userId, Name = name, Year = request.year };

            _db.TaxProfiles.Add(profile);
        }

        profile.Name = name;
        profile.Percent = request.percent;
        profile.FixedMonthly = request.fixed_monthly;
        profile.SocialMonthly = request.social_monthly;
        profile.AnnualLimit = request.annual_limit;
        profile.Basis = request.basis == "earned" ? "earned" : "paid";
        profile.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return profile;
    }

    public async Task DeleteAsync(int userId, int year, CancellationToken ct)
    {
        await _db.TaxProfiles
            .Where(row => row.UserId == userId && row.Year == year)
            .ExecuteDeleteAsync(ct);
    }

    public sealed record Reading(TaxProfile Profile, TaxYear.Reading Figures, bool Fell, TaxIncome Income);

    /// <summary>The year read against the profile, in the currency asked for.</summary>
    /// <param name="baseCurrency">The currency to count the income in; the hryvnia when none is given. A ceiling has
    /// no currency of its own, so it is read in this one.</param>
    public async Task<Reading?> ReadAsync(
        int userId, int year, DateOnly today, CancellationToken ct, string? baseCurrency = null)
    {
        var profile = await GetAsync(userId, year, ct);

        if (profile is null) return null;

        var target = string.IsNullOrWhiteSpace(baseCurrency) ? "UAH" : NbuRateClient.Normalise(baseCurrency);

        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);

        TaxIncome? income = null;

        if (profile.Basis == "paid")
        {
            var payouts = await _db.Payouts
                .AsNoTracking()
                // The day the money arrived, not the period it was for: a
                // ceiling counts what landed in the year, and January's wage
                // paid in February belongs to February.
                .Where(payout => payout.UserId == userId
                    && payout.ReceivedOn >= from
                    && payout.ReceivedOn <= to)
                .ToArrayAsync(ct);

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
