using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;
using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.business.Services;

/// <summary>Turns a crossed goal into one push.</summary>
public sealed class GoalCelebrator
{
    /// <summary>Year on purpose excluded: summing 365 days on every save is not worth it.</summary>
    private static readonly GoalPeriod[] Watched = [GoalPeriod.Day, GoalPeriod.Week, GoalPeriod.Month];

    private readonly IShifterQuery _query;
    private readonly IShifterCommand _command;
    private readonly IPushNotifier _push;

    public GoalCelebrator(IShifterQuery query, IShifterCommand command, IPushNotifier push)
    {
        _query = query;
        _command = command;
        _push = push;
    }

    /// <summary>The goals that could still earn a cheer around this date — pure, so testable.</summary>
    // The target is the one the statistics page and the dashboard tile read
    // over the same period (GoalCalculator.TargetOver, the shared goal rule),
    // so the push and the meter cannot call one month differently.
    public static IEnumerable<(Goal Goal, DateOnly From, DateOnly To, decimal Target)> Candidates(
        IEnumerable<Goal> goals, DateOnly date)
    {
        var list = goals.ToArray();

        foreach (var period in Watched)
        {
            var (from, to) = GoalCalculator.PeriodFor(period, date);

            if (GoalCalculator.TargetOver(list, period, from, to) is not { Goal: Goal goal } found) continue;

            if (goal.CelebratedOn == from) continue;

            yield return (goal, from, to, found.Target);
        }
    }

    public static bool Crossed(decimal target, decimal earned) => earned >= target;

    /// Supplied by the caller because the day handler it borrows is the one who knows how to price a stretch of…
    public async Task CheckAsync(
        int userId,
        DateOnly date,
        Func<DateOnly, DateOnly, Task<decimal>> earnedOver,
        CancellationToken ct)
    {
        var goals = await _query.GetGoalsAsync(userId, ct);

        foreach (var (goal, from, to, target) in Candidates(goals, date))
        {
            var earned = await earnedOver(from, to);

            if (!Crossed(target, earned)) continue;

            // The list above is a no-tracking read; stamping it would satisfy
            // nobody but this stack frame. Re-read tracked, re-check the stamp
            // in case a parallel save beat us to the same cheer.
            var tracked = await _query.GetGoalAsync(userId, goal.Id, ct);

            if (tracked is null || tracked.CelebratedOn == from) continue;

            tracked.CelebratedOn = from;
            await _command.UpdateGoalAsync(tracked, ct);

            // The trophy row: CelebratedOn above remembers only the latest
            // period; this is the shelf's material and is append-only.
            await _command.AddGoalCheerAsync(new GoalCheer
            {
                UserId = userId,
                Period = goal.Period,
                PeriodFrom = from,
                Amount = target,
            }, ct);

            var label = GoalHandler.PeriodName(goal.Period);

            await _push.NotifyAsync(
                userId,
                language => Cheer(language, target, goal.Period, label),
                "/stats",
                ct);
        }
    }

    /// <summary>The push for a goal reached: the figure the tile counted towards, in the default style, in the language the device asked for.</summary>
    public static (string Title, string Body) Cheer(string? language, decimal target, GoalPeriod period, string label)
    {
        // Goals carry no currency: they are counted in the person's own, and
        // nobody can tell a push how the page writes it.
        var amount = Figures.Money(target, MoneyStyle.Default.In(language));

        return language switch
        {
            "ru" => ("Цель достигнута 🎉", $"{amount} за {RuPeriod(period)} — есть!"),
            "uk" => ("Мета досягнута 🎉", $"{amount} за {UkPeriod(period)} — є!"),
            _ => ("Goal reached 🎉", $"{amount} for the {label} — done!"),
        };
    }

    private static string RuPeriod(GoalPeriod period) => period switch
    {
        GoalPeriod.Day => "день",
        GoalPeriod.Week => "неделю",
        GoalPeriod.Month => "месяц",
        _ => "год",
    };

    private static string UkPeriod(GoalPeriod period) => period switch
    {
        GoalPeriod.Day => "день",
        GoalPeriod.Week => "тиждень",
        GoalPeriod.Month => "місяць",
        _ => "рік",
    };
}
