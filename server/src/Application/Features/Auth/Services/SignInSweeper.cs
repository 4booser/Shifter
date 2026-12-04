using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>
/// Once a day, drops what is left of sign-ins long over: refresh tokens a
/// month past expiry and reset links a month past theirs. A row like that can
/// no longer be used or investigated, and it still says which device signed in
/// when. The per-person sweep on every sign-in never reaches an account that
/// is gone, so without this the rows of deleted accounts would stay for good.
/// </summary>
public sealed class SignInSweeper : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromDays(1);

    /// <summary>Not in the middle of a deploy: the first pass waits for the release to settle.</summary>
    private static readonly TimeSpan FirstPass = TimeSpan.FromMinutes(10);

    /// <summary>How long a reset link is kept after it stopped working.</summary>
    public static readonly TimeSpan ResetRetention = TimeSpan.FromDays(30);

    private readonly IServiceScopeFactory _scopes;

    public SignInSweeper(IServiceScopeFactory scopes) => _scopes = scopes;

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

                var (tokens, resets) = await SweepAsync(scope.ServiceProvider, DateTime.UtcNow, ct);

                Log.Information(
                    "Swept {Tokens} old refresh tokens and {Resets} old reset links",
                    tokens,
                    resets);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error(exception, "The sign-in sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>One pass, for the timer and for a test.</summary>
    public static async Task<(int Tokens, int Resets)> SweepAsync(
        IServiceProvider services,
        DateTime now,
        CancellationToken ct)
    {
        int tokens = await services.GetRequiredService<ITokenCommand>().DeleteExpiredAsync(ct);

        DateTime cutoff = now - ResetRetention;

        int resets = await services.GetRequiredService<ShifterDbContext>().PasswordResets
            .Where(reset => reset.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(ct);

        return (tokens, resets);
    }
}
