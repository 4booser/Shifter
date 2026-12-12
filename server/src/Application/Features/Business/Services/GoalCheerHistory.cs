using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Business.Services;

/// <summary>One goal crossed, as the trophy shelf lists it.</summary>
public sealed record GoalCheerDto(string period, string period_from, decimal amount, DateTime celebrated_at);

/// <summary>The trophy shelf, and the run of closed weeks it ends in.</summary>
public sealed record GoalHistoryDto(int weekly_streak, IEnumerable<GoalCheerDto> cheers);

/// <summary>
/// The goals somebody has already crossed. A plain read of rows the goal check wrote, with nothing to work out
/// beyond the streak, so it reads the context directly rather than through the money seam.
/// </summary>
public sealed class GoalCheerHistory
{
    private readonly ShifterDbContext _db;
    private readonly UserToday _today;

    public GoalCheerHistory(ShifterDbContext db, UserToday today)
    {
        _db = db;
        _today = today;
    }

    /// <summary>Every crossed goal, kept, newest first, the last sixty of them; and the current run of closed weeks.</summary>
    public async Task<GoalHistoryDto> OfAsync(int userId, CancellationToken ct)
    {
        var cheers = await _db.GoalCheers
            .AsNoTracking()
            .Where(cheer => cheer.UserId == userId)
            .OrderByDescending(cheer => cheer.PeriodFrom)
            .ToArrayAsync(ct);

        var streak = GoalStreaks.Weekly(
            cheers.Where(cheer => cheer.Period == GoalPeriod.Week)
                .Select(cheer => cheer.PeriodFrom),
            await _today.OfAsync(userId, ct));

        return new GoalHistoryDto(
            streak,
            cheers.Take(60).Select(cheer => new GoalCheerDto(
                GoalHandler.PeriodName(cheer.Period),
                cheer.PeriodFrom.ToString("yyyy-MM-dd"),
                cheer.Amount,
                cheer.CelebratedAt)));
    }
}
