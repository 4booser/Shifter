using System.Data.Common;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Tests;

/// <summary>Fails the one statement a test names, the way a dropped connection or a restart in the middle of a request would, so the test can look at what the request left behind.</summary>
public sealed class Breaker : DbCommandInterceptor
{
    private volatile string? _fragment;
    private int _tripped;

    /// <summary>How many statements it has failed.</summary>
    public int Tripped => _tripped;

    /// <summary>From now on, a statement holding this text is not run.</summary>
    public void Arm(string fragment) => _fragment = fragment;

    public void Disarm() => _fragment = null;

    /// <summary>The application with this breaker on its main database, and whatever else the test wants changed.</summary>
    public WebApplicationFactory<Program> On(
        WebApplicationFactory<Program> api, Action<IServiceCollection>? more = null)
        => api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.ConfigureDbContext<ShifterDbContext>(options => options.AddInterceptors(this));

            more?.Invoke(services);
        }));

    private void Check(DbCommand command)
    {
        if (_fragment is not string fragment) return;
        if (!command.CommandText.Contains(fragment, StringComparison.Ordinal)) return;

        Interlocked.Increment(ref _tripped);

        throw new InvalidOperationException($"The test asked for this statement to fail: {fragment}");
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command);

        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Check(command);

        return base.NonQueryExecutingAsync(command, eventData, result, ct);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command);

        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
    {
        Check(command);

        return base.ReaderExecutingAsync(command, eventData, result, ct);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command);

        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken ct = default)
    {
        Check(command);

        return base.ScalarExecutingAsync(command, eventData, result, ct);
    }
}
