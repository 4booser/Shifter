using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Application.Features.Telegram;
using Shifter.Infrastructure;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Demo;

/// <summary>
/// Every hour, removes the demonstration accounts whose time is up. They used
/// to go only when somebody pressed the button for a new one, so without new
/// visitors the old ones stayed, and they went straight out of the users table
/// rather than the way an account is deleted: a team a visitor had made was
/// left with an owner who did not exist, its code could never be changed and
/// it could never be deleted, and their chat, reviews and swaps stayed behind
/// naming nobody. Each one now leaves exactly as a person closing their account
/// does.
/// </summary>
public sealed class DemoSweeper : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromHours(1);

    /// <summary>Not in the middle of a deploy: the first pass waits for the release to settle.</summary>
    private static readonly TimeSpan FirstPass = TimeSpan.FromMinutes(5);

    /// <summary>How many a pass takes at most. A demonstration is a few hundred rows; a backlog goes over a few hours rather than in one long write.</summary>
    public const int PerPass = 50;

    private readonly IServiceScopeFactory _scopes;

    public DemoSweeper(IServiceScopeFactory scopes) => _scopes = scopes;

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

                if (swept > 0) Log.Information("Swept {Count} expired demonstration accounts", swept);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error(exception, "The demonstration sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>One pass, for the timer and for a test. Returns how many accounts went.</summary>
    public static async Task<int> SweepAsync(IServiceProvider services, DateTime now, CancellationToken ct)
    {
        var db = services.GetRequiredService<ShifterDbContext>();
        var users = services.GetRequiredService<IUserCommand>();
        var tokens = services.GetRequiredService<ITokenCommand>();
        var gate = services.GetRequiredService<SessionGate>();
        var codes = services.GetRequiredService<TelegramLinkCodes>();

        var stale = await db.Users
            .AsNoTracking()
            .Where(row => row.DemoUntil != null && row.DemoUntil < now)
            .OrderBy(row => row.Id)
            .Take(PerPass)
            .ToArrayAsync(ct);

        int swept = 0;

        foreach (var user in stale)
        {
            try
            {
                // In the order an account delete takes: the sessions first,
                // which live in a database of their own with no key back to
                // the account, so a sweep that fails halfway leaves a
                // demonstration nobody can reach rather than sessions reaching
                // nothing.
                await tokens.DeleteAllAsync(user.Id, ct);
                await users.DeleteAsync(user, ct);

                gate.ForgetUser(user.Id);
                codes.Forget(user.Id);

                swept += 1;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // One account that will not go does not keep the rest: it is
                // tried again next hour, and the log says which.
                Log.Warning(exception, "Demonstration account {UserId} could not be swept", user.Id);
            }
        }

        return swept;
    }
}
