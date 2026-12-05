using System.Data.Common;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Tests;

/// <summary>
/// Stands between the application and its database for one test. It fails the
/// statement the test names, the way a dropped connection or a restart in the
/// middle of a request would, or lets something else reach the database just
/// ahead of it, the way another request does, so the test can look at what the
/// request left behind.
/// </summary>
public sealed class Breaker : DbCommandInterceptor
{
    private sealed record Gap(string Fragment, Func<Task> Meanwhile);

    private sealed record Watch(string Fragment, TaskCompletionSource Sent);

    private sealed record CommitGap(string Fragment, Func<Task> Meanwhile)
    {
        /// <summary>The transaction that ran the statement, once one has.</summary>
        public volatile DbTransaction? Seen;
    }

    private volatile string? _fragment;
    private volatile bool _once;
    private volatile Watch? _watch;
    private Gap? _gap;
    private CommitGap? _commitGap;
    private int _tripped;
    private int _deadlocks;

    /// <summary>How many statements it has failed.</summary>
    public int Tripped => _tripped;

    /// <summary>How many statements the database itself gave up on because two requests were each waiting for the other.</summary>
    public int Deadlocks => _deadlocks;

    /// <summary>From now on, a statement holding this text is not run.</summary>
    public void Arm(string fragment)
    {
        _once = false;
        _fragment = fragment;
    }

    /// <summary>
    /// The next statement holding this text fails the way a connection that
    /// will be back does, and the one after it goes through. The application
    /// is set to try such a write again; this is how a test watches it do so.
    /// </summary>
    public void Stumble(string fragment)
    {
        _once = true;
        _fragment = fragment;
    }

    public void Disarm() => _fragment = null;

    /// <summary>Once, just before the next statement holding this text, something else happens: the gap between two statements of one request, which is where another request lands.</summary>
    public void Before(string fragment, Func<Task> meanwhile)
        => Volatile.Write(ref _gap, new Gap(fragment, meanwhile));

    /// <summary>Once, just before the transaction that runs a statement holding this text commits: the last moment of a request that has made up its mind, which no statement of its own marks.</summary>
    public void BeforeCommitOf(string fragment, Func<Task> meanwhile)
        => Volatile.Write(ref _commitGap, new CommitGap(fragment, meanwhile));

    /// <summary>Completes when the next statement holding this text is on its way to the database, which is how a test tells how far a request has got.</summary>
    public Task Sent(string fragment)
    {
        var watch = new Watch(fragment, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        _watch = watch;

        return watch.Sent.Task;
    }

    /// <summary>The application with this breaker on its main database, and whatever else the test wants changed.</summary>
    public WebApplicationFactory<Program> On(
        WebApplicationFactory<Program> api, Action<IServiceCollection>? more = null)
        => api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.ConfigureDbContext<ShifterDbContext>(options => options.AddInterceptors(this, new Commits(this)));

            more?.Invoke(services);
        }));

    private async ValueTask CheckAsync(DbCommand command)
    {
        if (_watch is { } watch && command.CommandText.Contains(watch.Fragment, StringComparison.Ordinal))
        {
            _watch = null;
            watch.Sent.TrySetResult();
        }

        if (Volatile.Read(ref _commitGap) is { Seen: null } commitGap
            && command.Transaction is not null
            && command.CommandText.Contains(commitGap.Fragment, StringComparison.Ordinal))
        {
            commitGap.Seen = command.Transaction;
        }

        Gap? gap = Volatile.Read(ref _gap);

        // Taken down before it runs: what happens in the gap may well come
        // through here too, and must not find itself waiting.
        if (gap is not null
            && command.CommandText.Contains(gap.Fragment, StringComparison.Ordinal)
            && Interlocked.CompareExchange(ref _gap, null, gap) == gap)
        {
            await gap.Meanwhile();
        }

        if (_fragment is not string fragment) return;
        if (!command.CommandText.Contains(fragment, StringComparison.Ordinal)) return;

        Interlocked.Increment(ref _tripped);

        if (_once)
        {
            _fragment = null;

            // The one kind of failure the retry takes for a database that is
            // only away for a moment.
            throw new TimeoutException($"The test asked for this statement to fail once: {fragment}");
        }

        throw new InvalidOperationException($"The test asked for this statement to fail: {fragment}");
    }

    private async ValueTask CommittingAsync(DbTransaction transaction)
    {
        CommitGap? gap = Volatile.Read(ref _commitGap);

        if (gap is not null
            && ReferenceEquals(gap.Seen, transaction)
            && Interlocked.CompareExchange(ref _commitGap, null, gap) == gap)
        {
            await gap.Meanwhile();
        }
    }

    /// <summary>Where commits are seen; a command interceptor never is.</summary>
    private sealed class Commits(Breaker breaker) : DbTransactionInterceptor
    {
        public override InterceptionResult TransactionCommitting(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
        {
            breaker.CommittingAsync(transaction).AsTask().GetAwaiter().GetResult();

            return base.TransactionCommitting(transaction, eventData, result);
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default)
        {
            await breaker.CommittingAsync(transaction);

            return await base.TransactionCommittingAsync(transaction, eventData, result, ct);
        }
    }

    private void Check(DbCommand command) => CheckAsync(command).AsTask().GetAwaiter().GetResult();

    private void Note(CommandErrorEventData failure)
    {
        if (failure.Exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected })
            Interlocked.Increment(ref _deadlocks);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        Note(eventData);

        base.CommandFailed(command, eventData);
    }

    public override Task CommandFailedAsync(
        DbCommand command, CommandErrorEventData eventData, CancellationToken ct = default)
    {
        Note(eventData);

        return base.CommandFailedAsync(command, eventData, ct);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command);

        return base.NonQueryExecuting(command, eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        await CheckAsync(command);

        return await base.NonQueryExecutingAsync(command, eventData, result, ct);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command);

        return base.ReaderExecuting(command, eventData, result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        await CheckAsync(command);

        return await base.ReaderExecutingAsync(command, eventData, result, ct);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command);

        return base.ScalarExecuting(command, eventData, result);
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken ct = default)
    {
        await CheckAsync(command);

        return await base.ScalarExecutingAsync(command, eventData, result, ct);
    }
}
