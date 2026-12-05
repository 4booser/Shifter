using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Shifter.Application.Common.Time;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Money;

/// <summary>A nudge that payments are waiting for the rate of the day they arrived.</summary>
// Writing a payment down never waits on the bank: it is saved with the rate
// already remembered for its day, or with none, and the rate is filled in
// here afterwards. In memory on purpose; a restart loses only the nudge, and
// the next sweep finds the payments anyway.
public sealed class PayoutRateQueue
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>Asks for a sweep soon. Several asks before it runs are one sweep.</summary>
    public void Nudge()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A sweep is owed already, and it will find this payment too.
        }
    }

    /// <summary>Waits for a nudge, or for the time given, whichever is first.</summary>
    public Task WaitAsync(TimeSpan longest, CancellationToken ct) => _signal.WaitAsync(longest, ct);
}

/// <summary>Fills in the rate on payments that were written down without one.</summary>
public sealed class PayoutRateFiller
{
    /// <summary>How many payments one sweep looks at, newest first.</summary>
    public const int Batch = 200;

    private readonly ShifterDbContext _db;
    private readonly IServiceScopeFactory _scopes;
    private readonly NbuRateClient _bank;
    private readonly AppClock _clock;

    public PayoutRateFiller(
        ShifterDbContext db, IServiceScopeFactory scopes, NbuRateClient bank, AppClock? clock = null)
    {
        _db = db;
        _scopes = scopes;
        _bank = bank;
        _clock = clock ?? new AppClock();
    }

    /// <summary>One sweep: each payment in a currency the bank quotes, already arrived and without a rate, gets the rate…</summary>
    /// <returns>How many payments were given a rate.</returns>
    public async Task<int> FillAsync(CancellationToken ct)
    {
        // The line RateService and the save draw between a rate that exists and
        // one that does not, the date in UTC; nobody's evening comes into it.
        // Kyiv's date runs ahead of it for two or three hours after midnight,
        // and a payment written down for Kyiv's today in those hours was given
        // yesterday's rate, for good, by the very sweep meant to wait for its own.
        var today = DateOnly.FromDateTime(_clock.UtcNow);
        var quoted = NbuRateClient.Known.Where(code => code != "UAH").ToArray();

        // A payment dated ahead has no rate yet: the day it arrives on has not
        // been published, and today's rate written onto it would be a guess.
        // Only currencies that can be given a rate are read: hryvnia payments
        // never get one, and taking the batch first and dropping them after
        // let a few hundred of them crowd out the zloty that was waiting.
        var waiting = await _db.Payouts
            .AsNoTracking()
            .Where(payout => payout.RateToBase == null
                && payout.ReceivedOn <= today
                && quoted.Contains(payout.Currency.ToUpper()))
            .OrderByDescending(payout => payout.Id)
            .Take(Batch)
            .Select(payout => new { payout.Id, payout.Currency, payout.ReceivedOn })
            .ToListAsync(ct);

        var filled = 0;

        foreach (var group in waiting
                     .GroupBy(payout => (Code: NbuRateClient.Code(payout.Currency), payout.ReceivedOn)))
        {
            // Still down: the rest of the sweep would only find that out again.
            if (_bank.IsDown) break;

            // A context of its own for the rates: one that lost a race to
            // store a day's rate keeps the failed row, and would fail the
            // payments saved after it as well.
            using var scope = _scopes.CreateScope();

            var found = await scope.ServiceProvider.GetRequiredService<RateService>()
                .OnAsync([group.Key.Code], group.Key.ReceivedOn, ct);

            if (!found.TryGetValue(group.Key.Code, out var pair)) continue;

            // Written only where the payment is still the money it was when it
            // was read: an edit made while the bank was being asked moved it
            // to another day or currency, and this rate is not its rate.
            var ids = group.Select(payout => payout.Id).ToArray();
            var code = group.Key.Code;
            var on = group.Key.ReceivedOn;

            filled += await _db.Payouts
                .Where(payout => ids.Contains(payout.Id)
                    && payout.RateToBase == null
                    && payout.ReceivedOn == on
                    && payout.Currency.ToUpper() == code)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(payout => payout.RateToBase, pair.Rate)
                    .SetProperty(payout => payout.RateOn, pair.On), ct);
        }

        return filled;
    }
}

/// <summary>Sweeps for payments without a rate when nudged, and every so often regardless.</summary>
public sealed class PayoutRateWorker : BackgroundService
{
    /// <summary>The sweep that runs without a nudge, for payments recorded while the bank was down.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    /// <summary>A moment after starting, before the first sweep, so the application is up first.</summary>
    private static readonly TimeSpan First = TimeSpan.FromMinutes(1);

    private readonly PayoutRateQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PayoutRateWorker> _logger;

    public PayoutRateWorker(PayoutRateQueue queue, IServiceScopeFactory scopes, ILogger<PayoutRateWorker> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var wait = First;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _queue.WaitAsync(wait, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            wait = Every;

            try
            {
                using var scope = _scopes.CreateScope();

                await scope.ServiceProvider.GetRequiredService<PayoutRateFiller>().FillAsync(ct);
            }
            // Only the application stopping ends the loop. A sweep that failed
            // leaves the payments as they were, and the next one tries again.
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "Filling in payment rates failed");
            }
        }
    }
}
