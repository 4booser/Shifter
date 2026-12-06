using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Tests;

/// <summary>A brief is worded by the model behind the answer that already holds ours, once for each day and language.</summary>
public class BriefWordingQueueTests
{
    private static readonly DateOnly Day = new(2026, 12, 6);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BriefFacts Earned(decimal month)
        => new("2026-12-06", "Sunday", null, null, null, month, 0, 0, null, null, month, 0, 0, null, 0, null, null, []);

    [Fact]
    public async Task A_brief_asked_for_twice_before_the_model_got_to_it_is_worded_once_from_the_newer_facts()
    {
        BriefWordingQueue queue = new();

        queue.Enqueue(new BriefWording(1, Day, "ru", Earned(100m)));
        queue.Enqueue(new BriefWording(1, Day, "ru", Earned(250m)));

        Assert.Equal(1, queue.Unfinished);

        var taken = await queue.TakeAsync(Ct);

        Assert.Equal(250m, taken.Facts.MonthEarned);

        queue.Finished();

        Assert.Equal(0, queue.Unfinished);
    }

    [Fact]
    public async Task Another_language_another_day_or_another_person_is_a_wording_of_its_own()
    {
        BriefWordingQueue queue = new();

        queue.Enqueue(new BriefWording(1, Day, "ru", Earned(100m)));
        queue.Enqueue(new BriefWording(1, Day, "uk", Earned(100m)));
        queue.Enqueue(new BriefWording(1, Day.AddDays(1), "ru", Earned(100m)));
        queue.Enqueue(new BriefWording(2, Day, "ru", Earned(100m)));

        Assert.Equal(4, queue.Unfinished);

        for (var taken = 0; taken < 4; taken++)
        {
            await queue.TakeAsync(Ct);
            queue.Finished();
        }

        Assert.Equal(0, queue.Unfinished);
    }

    [Fact]
    public async Task A_brief_asked_for_again_while_the_model_words_it_is_worded_again()
    {
        BriefWordingQueue queue = new();

        queue.Enqueue(new BriefWording(1, Day, "ru", Earned(100m)));

        await queue.TakeAsync(Ct);

        // The month moved while the model was thinking about the old one.
        queue.Enqueue(new BriefWording(1, Day, "ru", Earned(300m)));

        Assert.Equal(2, queue.Unfinished);

        queue.Finished();

        Assert.Equal(300m, (await queue.TakeAsync(Ct)).Facts.MonthEarned);

        queue.Finished();

        Assert.Equal(0, queue.Unfinished);
    }
}
