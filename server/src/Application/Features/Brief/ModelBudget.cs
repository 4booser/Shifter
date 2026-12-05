using Microsoft.Extensions.Options;

namespace Shifter.Application.Features.Brief;

/// <summary>How often the model may be asked: so many times an hour for one account, so many a day for everybody. Every call to it is paid for, so the count is kept here, at the call, rather than at the routes that may lead to one — most requests for a brief are answered from what was already written and cost nothing. Whoever is refused writes in our own words instead, which is what happens when the model is down as well; nobody is shown an error for it.</summary>
public sealed class ModelBudget
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly int _perAccount;
    private readonly int _forEverybody;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();

    /// <summary>For each account that has asked lately: when its hour opened, and what it has taken of it.</summary>
    private readonly Dictionary<int, (long OpenedAt, int Taken)> _accounts = [];

    private DateOnly _day;
    private int _takenToday;

    public ModelBudget(IOptions<BriefOptions> options, TimeProvider? clock = null)
    {
        _perAccount = options.Value.HourlyPerAccount;
        _forEverybody = options.Value.DailyForEverybody;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>One call taken: whose it was, and the hour and the day it was counted in, so that handing it back gives it to those and to no later ones.</summary>
    public readonly record struct Taking(int UserId, long OpenedAt, DateOnly Day);

    /// <summary>Takes one call for this account, or says there is none left to take.</summary>
    public bool TryTake(int userId) => TryTake(userId, out _);

    /// <inheritdoc cref="TryTake(int)"/>
    public bool TryTake(int userId, out Taking taking)
    {
        taking = default;

        lock (_gate)
        {
            long now = _clock.GetTimestamp();
            DateOnly today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);

            if (today != _day)
            {
                _day = today;
                _takenToday = 0;
            }

            // The hour opens on the first call, like the limits on the routes.
            if (!_accounts.TryGetValue(userId, out var mine)
                || _clock.GetElapsedTime(mine.OpenedAt, now) >= Hour)
            {
                mine = (now, 0);
            }

            // Both are looked at before either is charged, so a call refused
            // by one is not spent from the other.
            if (mine.Taken >= _perAccount || _takenToday >= _forEverybody) return false;

            _accounts[userId] = (mine.OpenedAt, mine.Taken + 1);
            _takenToday += 1;
            taking = new Taking(userId, mine.OpenedAt, _day);

            Forget(now);

            return true;
        }
    }

    /// <summary>
    /// Hands back a call that was taken and never answered: the model refused it, was busy, or was not reached. Only
    /// an answer is paid for, and an hour spent on a model that was down would leave the account on our own words
    /// for the rest of it after the model came back. It goes back only to the hour and the day it was taken from: an
    /// hour or a day that opened while the model was being asked has counted only its own calls, and taking one off
    /// would let somebody past the limit.
    /// </summary>
    public void GiveBack(Taking taking)
    {
        lock (_gate)
        {
            if (_accounts.TryGetValue(taking.UserId, out var mine)
                && mine.OpenedAt == taking.OpenedAt
                && mine.Taken > 0)
            {
                _accounts[taking.UserId] = (mine.OpenedAt, mine.Taken - 1);
            }

            if (_day == taking.Day && _takenToday > 0) _takenToday -= 1;
        }
    }

    /// <summary>Drops the accounts whose hour is over. An hour that has ended holds nothing a new one would not, and without this the table would keep one entry for everybody who ever asked.</summary>
    private void Forget(long now)
    {
        if (_accounts.Count < 1_024) return;

        foreach (int userId in _accounts
                     .Where(entry => _clock.GetElapsedTime(entry.Value.OpenedAt, now) >= Hour)
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _accounts.Remove(userId);
        }
    }
}
