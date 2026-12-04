using System.Collections.Concurrent;
using Shifter.Application.Common.Exceptions;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>
/// Counts wrong answers and closes a door after too many.
///
/// A door is any key: the second factor and the password checks behind a
/// signed-in session use one per account. Signing in with a password uses two
/// counts, so that guessing is stopped without handing a stranger the power to
/// lock the owner out:
/// <list type="bullet">
/// <item>per login and address: five wrong passwords in a quarter hour close
/// the door to that login from that address for a quarter hour, for the right
/// password too, or it would not stop guessing;</item>
/// <item>per login from anywhere: a higher count that, once passed, keeps out
/// callers the login has never been seen succeed from, so guessing spread over
/// many addresses is held up too. A device holding a mark from an earlier
/// sign-in, and an address the login signed in from before, are not stopped
/// by it.</item>
/// </list>
/// </summary>
public sealed class LoginThrottle
{
    public const int Limit = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>Wrong passwords for one login from all addresses together before strangers are kept out.</summary>
    public const int SharedLimit = 20;

    /// <summary>How long an address a login signed in from is remembered as its own.</summary>
    public static readonly TimeSpan KnownFor = TimeSpan.FromDays(30);

    /// <summary>Past this many remembered entries the stale ones are swept out on the way.</summary>
    private const int Crowd = 50_000;

    private const string Shut = "Too many attempts. The door is closed for a while; try again later.";

    private sealed record Entry(int Fails, DateTimeOffset FirstFailAt, DateTimeOffset? LockedUntil);

    private readonly ConcurrentDictionary<string, Entry> _doors = new();
    private readonly ConcurrentDictionary<string, Entry> _shared = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _known = new();
    private readonly Func<DateTimeOffset> _now;

    public LoginThrottle(Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // ==== A door by key ====

    /// <summary>Throws 429 while the door is shut; otherwise does nothing.</summary>
    public void EnsureOpen(string key) => EnsureOpen(_doors, Key(key));

    public void RecordFailure(string key) => RecordFailure(_doors, Key(key), Limit);

    public void Reset(string key) => _doors.TryRemove(Key(key), out _);

    // ==== Signing in with a password ====

    /// <summary>Throws 429 while this login is shut to this caller; otherwise does nothing.</summary>
    public void EnsureOpen(string login, string address, bool trustedDevice)
    {
        EnsureOpen(_doors, Pair(login, address));

        if (trustedDevice || IsKnown(login, address)) return;

        EnsureOpen(_shared, login);
    }

    public void RecordFailure(string login, string address)
    {
        RecordFailure(_doors, Pair(login, address), Limit);
        RecordFailure(_shared, login, SharedLimit);
    }

    /// <summary>The password held: this address's count starts over, and the address is remembered as one the login uses. The count from everywhere stays; the owner getting in says nothing about the guessing elsewhere.</summary>
    public void Succeeded(string login, string address)
    {
        DateTimeOffset now = _now();

        _doors.TryRemove(Pair(login, address), out _);

        if (_known.Count > Crowd) Sweep(now);

        _known[Pair(login, address)] = now;
    }

    /// <summary>A reset link was used: the person proved they hold the mailbox, and every door on the login opens. The addresses it was known from are forgotten with the old password: whoever signed in with that one is a stranger again.</summary>
    public void Release(string login)
    {
        string prefix = login + "\n";

        _shared.TryRemove(login, out _);

        foreach (string door in _doors.Keys)
            if (door.StartsWith(prefix, StringComparison.Ordinal)) _doors.TryRemove(door, out _);

        ForgetAddresses(login);
    }

    /// <summary>The password changed: the addresses the old one was typed at are no longer the owner's by that alone.</summary>
    public void ForgetAddresses(string login)
    {
        string prefix = login + "\n";

        foreach (string known in _known.Keys)
            if (known.StartsWith(prefix, StringComparison.Ordinal)) _known.TryRemove(known, out _);
    }

    private bool IsKnown(string login, string address)
        => _known.TryGetValue(Pair(login, address), out var at) && _now() - at < KnownFor;

    // ==== The count itself ====

    private void EnsureOpen(ConcurrentDictionary<string, Entry> doors, string key)
    {
        if (!doors.TryGetValue(key, out var entry) || entry.LockedUntil is null) return;

        var left = entry.LockedUntil.Value - _now();

        if (left <= TimeSpan.Zero)
        {
            // Served its time; the next failure starts a fresh count.
            doors.TryRemove(key, out _);
            return;
        }

        throw new TooManyAttemptsException(Shut, left);
    }

    private void RecordFailure(ConcurrentDictionary<string, Entry> doors, string key, int limit)
    {
        var now = _now();

        if (doors.Count > Crowd) Sweep(doors, now);

        doors.AddOrUpdate(
            key,
            _ => new Entry(1, now, limit <= 1 ? now + Window : null),
            (_, entry) =>
            {
                // Old misses do not add up forever: outside the window the
                // count restarts instead of ambushing a forgetful typist. A
                // lock that has run out starts over the same way.
                if ((entry.LockedUntil is null && now - entry.FirstFailAt > Window)
                    || entry.LockedUntil <= now)
                    return new Entry(1, now, null);

                var fails = entry.Fails + 1;

                return fails >= limit
                    ? new Entry(fails, entry.FirstFailAt, entry.LockedUntil ?? now + Window)
                    : entry with { Fails = fails };
            });
    }

    private static void Sweep(ConcurrentDictionary<string, Entry> doors, DateTimeOffset now)
    {
        foreach (var (key, entry) in doors)
        {
            bool over = entry.LockedUntil is { } until
                ? until <= now
                : now - entry.FirstFailAt > Window;

            if (over) doors.TryRemove(key, out _);
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, at) in _known)
            if (now - at >= KnownFor) _known.TryRemove(key, out _);
    }

    private static string Key(string key) => key.Trim().ToLowerInvariant();

    /// <summary>The login exactly as typed, the way the database compares it: "Ivan" and "ivan" are two accounts, and one must not be able to clear or earn anything for the other. A newline cannot be part of a login or an address, so the pair cannot be confused with a plain key.</summary>
    private static string Pair(string login, string address) => $"{login}\n{address}";
}
