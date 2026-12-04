using Microsoft.EntityFrameworkCore;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Money;

/// <summary>What one currency was worth on one day, remembered.</summary>
public sealed class RateService
{
    /// <summary>How far back a stale rate may be stretched.</summary>
    private const int StaleDays = 7;

    /// <summary>How long one reading waits on the bank, the whole walk back included.</summary>
    /// <remarks>The bank answers in well under a second when it is up. Past this it is not up in any sense that helps
    /// somebody looking at a page: the reading goes on without the rate, and says which currency it could not convert.</remarks>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(4);

    private readonly ShifterDbContext _db;
    private readonly NbuRateClient _bank;

    public RateService(ShifterDbContext db, NbuRateClient bank)
    {
        _db = db;
        _bank = bank;
    }

    /// <summary>Hryvnia per unit for each code on that day, with the day each rate actually came from.</summary>
    /// <param name="askBank">False reads only what is remembered: for a caller that must not wait on the bank at all, and
    /// leaves the rest to be filled in later.</param>
    public async Task<Dictionary<string, (decimal Rate, DateOnly On)>> OnAsync(
        IEnumerable<string> codes, DateOnly date, CancellationToken ct, bool askBank = true)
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

        if (missing.Length > 0 && askBank && !_bank.IsDown)
        {
            // One allowance for the whole walk. Each day is its own request,
            // and a bank that hangs rather than refuses would otherwise be
            // waited on for every day of the week in turn.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);

            budget.CancelAfter(Budget);

            // The bank publishes nothing on a weekend, so walk back until
            // something exists — but only within the staleness window, and
            // only for codes we have nothing at all for.
            for (var back = 0; back <= StaleDays && missing.Length > 0; back++)
            {
                var on = asked.AddDays(-back);
                NbuRateClient.Answer answer;

                try
                {
                    answer = await _bank.RatesAsync(missing, on, budget.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Out of time, not stopped by the caller: the bank is too
                    // slow to be any use, and the next reading should not wait
                    // on it either.
                    _bank.MarkDown();

                    break;
                }

                // A bank that did not answer for this day will not answer for
                // the day before it either.
                if (!answer.Reached) break;

                foreach (var (code, rate) in answer.Found)
                {
                    found[code] = (rate, on);

                    _db.ExchangeRates.Add(new ExchangeRate { Code = code, Date = on, Rate = rate });
                }

                // A list for the day that leaves a code out says the bank does
                // not quote it, and an earlier day will not either: only a day
                // with no list at all is worth walking back from.
                missing = answer.Published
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
