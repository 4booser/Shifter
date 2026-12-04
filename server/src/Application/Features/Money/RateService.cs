using Microsoft.EntityFrameworkCore;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Money;

/// <summary>What one currency was worth on one day, remembered.</summary>
public sealed class RateService
{
    /// <summary>How far back a stale rate may be stretched.</summary>
    private const int StaleDays = 7;

    private readonly ShifterDbContext _db;
    private readonly NbuRateClient _bank;

    public RateService(ShifterDbContext db, NbuRateClient bank)
    {
        _db = db;
        _bank = bank;
    }

    /// <summary>Hryvnia per unit for each code on that day, with the day each rate actually came from.</summary>
    public async Task<Dictionary<string, (decimal Rate, DateOnly On)>> OnAsync(
        IEnumerable<string> codes, DateOnly date, CancellationToken ct)
    {
        // Only what the bank quotes is asked for; a code it does not is left
        // without a rate, and whoever asked reports it as unconverted.
        var wanted = codes
            .Select(NbuRateClient.Code)
            .Where(code => code != "UAH" && NbuRateClient.IsQuoted(code))
            .Distinct()
            .ToArray();

        Dictionary<string, (decimal, DateOnly)> found = [];

        if (wanted.Length == 0) return found;

        // A rate for a day in the future is not a fact yet; the newest one
        // that exists is the honest answer.
        var asked = date > DateOnly.FromDateTime(DateTime.UtcNow)
            ? DateOnly.FromDateTime(DateTime.UtcNow)
            : date;

        var stored = await _db.ExchangeRates
            .AsNoTracking()
            .Where(rate => wanted.Contains(rate.Code)
                && rate.Date <= asked
                && rate.Date >= asked.AddDays(-StaleDays))
            .ToArrayAsync(ct);

        foreach (var group in stored.GroupBy(rate => rate.Code))
        {
            var newest = group.OrderByDescending(rate => rate.Date).First();

            found[group.Key] = (newest.Rate, newest.Date);
        }

        var missing = wanted.Where(code => !found.ContainsKey(code)).ToArray();

        if (missing.Length > 0)
        {
            // The bank publishes nothing on a weekend, so walk back until
            // something exists — but only within the staleness window, and
            // only for codes we have nothing at all for.
            for (var back = 0; back <= StaleDays && missing.Length > 0; back++)
            {
                var on = asked.AddDays(-back);
                var (fetched, published) = await _bank.RatesAsync(missing, on, ct);

                foreach (var (code, rate) in fetched)
                {
                    found[code] = (rate, on);

                    _db.ExchangeRates.Add(new ExchangeRate { Code = code, Date = on, Rate = rate });
                }

                // A list for the day that leaves a code out says the bank does
                // not quote it, and an earlier day will not either: only a day
                // with no list at all is worth walking back from.
                missing = published
                    ? []
                    : missing.Where(code => !found.ContainsKey(code)).ToArray();
            }

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Two requests raced for the same day. The rate is the same
                // either way; the first one to land wins.
            }
        }

        return found;
    }

    /// <summary>One amount from one currency into another, through the hryvnia.</summary>
    public static decimal? Convert(
        decimal amount,
        string from,
        string to,
        IReadOnlyDictionary<string, (decimal Rate, DateOnly On)> rates)
    {
        // Compared as given. A code the bank does not quote has no rate and so
        // no conversion; folding it into the hryvnia turned tenge into hryvnia
        // one to one, and nothing said so.
        from = NbuRateClient.Code(from);
        to = NbuRateClient.Code(to);

        if (from == to) return amount;

        var fromRate = from == "UAH" ? NbuRateClient.Hryvnia : Look(from, rates);
        var toRate = to == "UAH" ? NbuRateClient.Hryvnia : Look(to, rates);

        if (fromRate is null || toRate is null or 0m) return null;

        return Kopecks.Round(amount * fromRate.Value / toRate.Value);
    }

    private static decimal? Look(
        string code, IReadOnlyDictionary<string, (decimal Rate, DateOnly On)> rates)
        => rates.TryGetValue(code, out var found) ? found.Rate : null;
}
