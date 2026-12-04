using Shifter.Api.Extensions;

using Xunit;

namespace Shifter.Tests;

/// <summary>The bytes of request bodies that may be on their way in at once.</summary>
public class BodyBudgetTests
{
    [Fact]
    public void One_caller_holds_no_more_than_their_own_share()
    {
        using var budget = new BodyBudget(everybody: 1_000, each: 400);

        using IDisposable? first = budget.Take("a", 300);

        Assert.NotNull(first);

        // A hundred left of the four: a body of a hundred and one has no room.
        Assert.Null(budget.Take("a", 101));

        using IDisposable? second = budget.Take("a", 100);

        Assert.NotNull(second);
        Assert.Null(budget.Take("a", 1));
    }

    [Fact]
    public void One_callers_share_is_not_anybody_elses()
    {
        using var budget = new BodyBudget(everybody: 1_000, each: 400);

        using IDisposable? mine = budget.Take("a", 400);
        using IDisposable? theirs = budget.Take("b", 400);

        Assert.NotNull(mine);
        Assert.NotNull(theirs);
    }

    [Fact]
    public void Everybody_together_holds_no_more_than_the_whole()
    {
        using var budget = new BodyBudget(everybody: 1_000, each: 400);

        using IDisposable? a = budget.Take("a", 400);
        using IDisposable? b = budget.Take("b", 400);

        Assert.NotNull(a);
        Assert.NotNull(b);

        // Two hundred left of the thousand, though this caller holds nothing.
        Assert.Null(budget.Take("c", 201));

        using IDisposable? c = budget.Take("c", 200);

        Assert.NotNull(c);
    }

    [Fact]
    public void A_caller_refused_for_the_whole_keeps_their_own_share()
    {
        using var budget = new BodyBudget(everybody: 500, each: 400);

        using IDisposable? a = budget.Take("a", 400);

        Assert.NotNull(a);
        Assert.Null(budget.Take("b", 300));

        // The refusal took nothing from the caller it refused: once there is
        // room in the whole, their share is all still there.
        a.Dispose();

        using IDisposable? b = budget.Take("b", 400);

        Assert.NotNull(b);
    }

    [Fact]
    public void What_was_taken_comes_back_when_its_request_is_over()
    {
        using var budget = new BodyBudget(everybody: 400, each: 400);

        IDisposable? held = budget.Take("a", 400);

        Assert.NotNull(held);
        Assert.Null(budget.Take("a", 400));
        Assert.Null(budget.Take("b", 400));

        held.Dispose();

        using IDisposable? again = budget.Take("b", 400);

        Assert.NotNull(again);
    }

    [Fact]
    public void Bytes_are_given_back_once_however_often_that_is_asked()
    {
        using var budget = new BodyBudget(everybody: 400, each: 400);

        IDisposable? first = budget.Take("a", 300);

        Assert.NotNull(first);

        first.Dispose();

        using IDisposable? second = budget.Take("a", 300);

        Assert.NotNull(second);

        // The first, asked again, has nothing left to give: were it to hand
        // its three hundred back a second time, this would fit.
        first.Dispose();

        Assert.Null(budget.Take("a", 200));
    }

    [Fact]
    public void More_than_one_caller_may_ever_hold_is_refused_rather_than_an_error()
    {
        using var budget = new BodyBudget(everybody: 1_000, each: 400);

        Assert.Null(budget.Take("a", 401));
        Assert.Null(budget.Take("a", 5_000_000_000));
    }

    [Fact]
    public void A_share_larger_than_the_whole_is_the_whole()
    {
        using var budget = new BodyBudget(everybody: 300, each: 900);

        Assert.Null(budget.Take("a", 301));

        using IDisposable? all = budget.Take("a", 300);

        Assert.NotNull(all);
    }
}
