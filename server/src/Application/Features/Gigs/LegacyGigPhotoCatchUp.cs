using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Infrastructure.Persistence;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Gigs;

/// <summary>Once, a little after the release starts, moves into GigPhotos the photos of any listing the previous
/// release posted while this one's migration was already done. See <see cref="LegacyGigPhotos"/>.</summary>
public sealed class LegacyGigPhotoCatchUp : BackgroundService
{
    /// <summary>Long enough for the previous release to have stopped taking listings.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopes;

    public LegacyGigPhotoCatchUp(IServiceScopeFactory scopes) => _scopes = scopes;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Settle, ct);

            using var scope = _scopes.CreateScope();

            await RunAsync(scope.ServiceProvider.GetRequiredService<ShifterDbContext>(), ct);
        }
        catch (OperationCanceledException)
        {
            // Stopping before it ran: the next start runs it.
        }
        catch (Exception exception)
        {
            Log.Warning(exception, "Could not carry over photos of listings posted during the deploy");
        }
    }

    public static Task RunAsync(ShifterDbContext db, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(LegacyGigPhotos.CopySql, ct);
}
