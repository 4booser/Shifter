using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Brief;

/// <summary>
/// Once a day, drops the briefs older than a week. A person's own old briefs
/// go whenever a new one is written for them, but somebody who stopped
/// opening the dashboard never has one written again, and a brief is a
/// sentence about one day's money that nobody reads after the next.
/// </summary>
public sealed class BriefSweeper : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromDays(1);

    /// <summary>Not in the middle of a deploy: the first pass waits for the release to settle.</summary>
    private static readonly TimeSpan FirstPass = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopes;

    public BriefSweeper(IServiceScopeFactory scopes) => _scopes = scopes;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(FirstPass, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(Period);

        do
        {
            try
            {
                using var scope = _scopes.CreateScope();

                int swept = await SweepAsync(scope.ServiceProvider, DateTime.UtcNow, ct);

                if (swept > 0) Log.Information("Swept {Count} old daily briefs", swept);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error(exception, "The daily brief sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>One pass, for the timer and for a test. Returns how many briefs went.</summary>
    public static Task<int> SweepAsync(IServiceProvider services, DateTime now, CancellationToken ct)
    {
        // By the server's day, with the same week the writer keeps. A
        // reader's own date is at most a day either side of it, so nothing
        // anybody could still be shown is within reach.
        var expired = DateOnly.FromDateTime(now).AddDays(-BriefService.BriefRetentionDays);

        return services.GetRequiredService<ShifterDbContext>().DailyBriefs
            .Where(brief => brief.Date < expired)
            .ExecuteDeleteAsync(ct);
    }
}
