using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Npgsql;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Telegram;

/// <summary>Whether this process is the one that reads the bot's updates.</summary>
public interface ITelegramLease
{
    /// <summary>True while this process holds the bot; asked before every poll. Takes it when nobody does.</summary>
    Task<bool> HoldAsync(CancellationToken ct);

    /// <summary>Lets the bot go, for another process to take.</summary>
    ValueTask LetGoAsync();
}

/// <summary>
/// Telegram hands getUpdates to one caller per bot and answers a second one
/// with 409. Two processes polling one bot would keep knocking each other off
/// and answer some messages twice, so only the one that holds a session-level
/// advisory lock in PostgreSQL polls; the rest ask again every so often. The
/// lock lives as long as its connection: a process that dies lets the bot go
/// with it, and the next to ask takes it.
/// </summary>
public sealed class TelegramLease : ITelegramLease, IAsyncDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private readonly long _key;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NpgsqlConnection? _held;

    public TelegramLease(IServiceScopeFactory scopes, IOptions<TelegramOptions> options)
    {
        _scopes = scopes;
        _key = KeyOf(options.Value.BotToken);
    }

    /// <summary>
    /// The lock's key, from the bot's token: two bots sharing a database do
    /// not wait on each other, two processes of one bot do. The single-key
    /// space, which the two-key locks taken elsewhere never share; what is
    /// kept of the token tells nothing about it.
    /// </summary>
    public static long KeyOf(string token)
        => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes("telegram:" + token)));

    public async Task<bool> HoldAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);

        try
        {
            if (_held is not null)
            {
                // Still ours only while the connection is: a database that
                // restarted dropped the lock with it, and another process may
                // hold it now. Checked once per poll, which is once in up to
                // twenty-five seconds.
                try
                {
                    await using var alive = new NpgsqlCommand("SELECT 1", _held);
                    await alive.ExecuteScalarAsync(ct);

                    return true;
                }
                catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
                {
                    await DropAsync();
                }
            }

            string connection;

            using (var scope = _scopes.CreateScope())
                connection = scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database.GetConnectionString()
                    ?? throw new InvalidOperationException("No connection string for the bot's lock.");

            // A connection of its own, outside the pool: the lock is the
            // session's, and a pooled connection handed back would carry it
            // off to whatever borrowed it next.
            var candidate = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection) { Pooling = false }.ConnectionString);

            try
            {
                await candidate.OpenAsync(ct);

                await using var take = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", candidate);
                take.Parameters.AddWithValue("key", _key);

                if (await take.ExecuteScalarAsync(ct) is true)
                {
                    _held = candidate;

                    return true;
                }
            }
            catch
            {
                await candidate.DisposeAsync();

                throw;
            }

            await candidate.DisposeAsync();

            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask LetGoAsync()
    {
        await _gate.WaitAsync();

        try
        {
            await DropAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync() => LetGoAsync();

    /// <summary>Closing the connection ends the session, and the lock with it.</summary>
    private async Task DropAsync()
    {
        if (_held is null) return;

        await _held.DisposeAsync();
        _held = null;
    }
}
