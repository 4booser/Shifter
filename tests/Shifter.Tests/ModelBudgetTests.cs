using Microsoft.Extensions.Options;

using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Tests;

/// <summary>The count of calls to the model, with the clock in hand.</summary>
public class ModelBudgetTests
{
    private static ModelBudget Budget(HandClock clock, int perAccount = 40, int forEverybody = 10_000) =>
        new(Options.Create(new BriefOptions
        {
            HourlyPerAccount = perAccount,
            DailyForEverybody = forEverybody,
        }), clock);

    private static int Taken(ModelBudget budget, int userId, int attempts)
    {
        var taken = 0;

        for (var i = 0; i < attempts; i++)
        {
            if (budget.TryTake(userId)) taken += 1;
        }

        return taken;
    }

    [Fact]
    public void One_account_gets_forty_calls_an_hour_as_shipped()
    {
        var budget = new ModelBudget(Options.Create(new BriefOptions()), new HandClock());

        Assert.Equal(40, Taken(budget, userId: 1, attempts: 100));
    }

    [Fact]
    public void One_accounts_hour_is_not_anybody_elses()
    {
        var budget = Budget(new HandClock(), perAccount: 3);

        Assert.Equal(3, Taken(budget, userId: 1, attempts: 10));
        Assert.Equal(3, Taken(budget, userId: 2, attempts: 10));
    }

    [Fact]
    public void The_hour_runs_from_the_first_call_and_then_starts_again()
    {
        var clock = new HandClock();
        var budget = Budget(clock, perAccount: 2);

        Assert.Equal(2, Taken(budget, userId: 1, attempts: 5));

        clock.Pass(TimeSpan.FromMinutes(59));
        Assert.False(budget.TryTake(1));

        clock.Pass(TimeSpan.FromMinutes(1));
        Assert.Equal(2, Taken(budget, userId: 1, attempts: 5));
    }

    [Fact]
    public void Everybody_together_cannot_pass_the_days_ceiling()
    {
        var budget = Budget(new HandClock(), perAccount: 5, forEverybody: 12);

        var taken = 0;

        for (var userId = 1; userId <= 10; userId++) taken += Taken(budget, userId, attempts: 5);

        Assert.Equal(12, taken);
    }

    [Fact]
    public void A_call_the_days_ceiling_refused_is_not_charged_to_the_account()
    {
        var clock = new HandClock(new DateTimeOffset(2026, 12, 3, 23, 30, 0, TimeSpan.Zero));
        var budget = Budget(clock, perAccount: 3, forEverybody: 1);

        Assert.True(budget.TryTake(1));

        // Refused for the day's sake, twice over.
        Assert.False(budget.TryTake(2));
        Assert.False(budget.TryTake(2));

        // Past midnight the day is new, and the hour of the account that was
        // refused is still whole.
        clock.Pass(TimeSpan.FromMinutes(31));
        Assert.Equal(1, Taken(budget, userId: 2, attempts: 1));
    }

    [Fact]
    public void The_days_ceiling_lifts_at_midnight_by_the_servers_clock()
    {
        var clock = new HandClock(new DateTimeOffset(2026, 12, 3, 23, 59, 0, TimeSpan.Zero));
        var budget = Budget(clock, perAccount: 100, forEverybody: 2);

        Assert.Equal(2, Taken(budget, userId: 1, attempts: 5));

        clock.Pass(TimeSpan.FromMinutes(2));

        Assert.Equal(2, Taken(budget, userId: 2, attempts: 5));
    }

    [Fact]
    public void A_call_given_back_can_be_taken_again_by_the_account_and_by_everybody()
    {
        var budget = Budget(new HandClock(), perAccount: 1, forEverybody: 1);

        Assert.True(budget.TryTake(1, out var taking));
        Assert.False(budget.TryTake(1));

        budget.GiveBack(taking);

        Assert.True(budget.TryTake(1));
    }

    /// <summary>A call that failed after the account's hour turned over goes back to the hour it came from, which is gone, and not to the new one.</summary>
    [Fact]
    public void A_call_given_back_after_the_hour_turned_does_not_lift_the_new_hour()
    {
        var clock = new HandClock();
        var budget = Budget(clock, perAccount: 1, forEverybody: 100);

        Assert.True(budget.TryTake(1, out var taking));

        clock.Pass(TimeSpan.FromMinutes(61));
        Assert.True(budget.TryTake(1));

        budget.GiveBack(taking);

        Assert.False(budget.TryTake(1));
    }

    /// <summary>The same for the day: a call taken before midnight and given back after it leaves the new day's count alone.</summary>
    [Fact]
    public void A_call_given_back_after_midnight_does_not_lift_the_new_day()
    {
        var clock = new HandClock(new DateTimeOffset(2026, 12, 3, 23, 59, 0, TimeSpan.Zero));
        var budget = Budget(clock, perAccount: 100, forEverybody: 1);

        Assert.True(budget.TryTake(1, out var taking));

        clock.Pass(TimeSpan.FromMinutes(2));
        Assert.True(budget.TryTake(2));

        budget.GiveBack(taking);

        Assert.False(budget.TryTake(3));
    }

    [Fact]
    public void A_ceiling_of_nothing_asks_the_model_for_nothing()
    {
        Assert.False(Budget(new HandClock(), perAccount: 0).TryTake(1));
        Assert.False(Budget(new HandClock(), forEverybody: 0).TryTake(1));
    }

    /// <summary>The table holds one entry per account that asked. It is swept as it grows, and sweeping must not give anybody their hour back early.</summary>
    [Fact]
    public void Forgetting_accounts_whose_hour_is_over_leaves_the_others_counted()
    {
        var clock = new HandClock();
        var budget = Budget(clock, perAccount: 1, forEverybody: 1_000_000);

        for (var userId = 1; userId <= 2_000; userId++) Assert.True(budget.TryTake(userId));

        clock.Pass(TimeSpan.FromMinutes(30));
        Assert.True(budget.TryTake(5_000));

        // The first two thousand are an hour old now; the one that came half
        // an hour later is not.
        clock.Pass(TimeSpan.FromMinutes(30));

        for (var userId = 6_000; userId < 8_000; userId++) Assert.True(budget.TryTake(userId));

        Assert.False(budget.TryTake(5_000));
        Assert.True(budget.TryTake(1));
    }
}
