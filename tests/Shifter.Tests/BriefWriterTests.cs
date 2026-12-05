using Shifter.Application.Common.Text;
using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Tests;

public class BriefWriterTests
{
    private static BriefFacts Facts(
        string? shift = "Бар",
        decimal earned = 12000,
        int shifts = 9,
        double hours = 72,
        decimal? goal = null,
        double? progress = null,
        int streak = 0,
        decimal tipsShare = 0m,
        string[]? highlights = null)
        => new(
            "2026-08-27", "Thursday", shift, shift is null ? null : "11:00", shift is null ? null : "19:00",
            earned, shifts, hours, goal, progress, 18000, streak, 2600, "14.08", tipsShare, 3, null,
            highlights ?? []);

    [Fact]
    public void A_working_day_leads_with_the_shift()
    {
        var (headline, body, tip, mood) = BriefWriter.Compose(Facts());

        Assert.Contains("Бар", headline);
        Assert.Contains("11:00", headline);
        Assert.Contains("9 смен", body);
        Assert.NotEmpty(tip);
        Assert.NotEmpty(mood);
    }

    [Fact]
    public void A_day_off_says_so_instead_of_inventing_a_shift()
    {
        var (headline, _, tip, _) = BriefWriter.Compose(Facts(shift: null));

        Assert.Equal("Сегодня выходной", headline);
        Assert.Contains("Выходной", tip);
    }

    [Fact]
    public void A_goal_in_reach_is_counted_down_not_celebrated_early()
    {
        var (_, body, _, _) = BriefWriter.Compose(Facts(earned: 12000, goal: 30000, progress: 0.4));

        Assert.Contains("До цели", body);
        Assert.Contains("40%", body);
    }

    [Fact]
    public void The_sums_follow_the_page_s_style()
    {
        // «zł» behind the sum on the page is «zł» behind it in the sentence.
        var zloty = new MoneyStyle("zł", false, 2, true, "ru", "UAH");
        var (_, body, _, _) = BriefWriter.Compose(Facts(earned: 12000.5m, goal: 30000, progress: 0.4), "ru", zloty);
        var flat = body.Replace('\u00a0', ' ');

        Assert.Contains("12 000,50 zł", flat);
        Assert.Contains("До цели 30 000 zł", flat);
        Assert.DoesNotContain("₴", flat);
    }

    [Fact]
    public void The_default_style_is_the_page_s_default()
    {
        var (_, body, _, _) = BriefWriter.Compose(Facts(earned: 842.8m));

        Assert.Contains("₴842,80", body);
    }

    [Fact]
    public void A_month_in_two_currencies_is_a_sum_per_currency_and_no_goal()
    {
        var facts = Facts(earned: 7240, goal: 30000, progress: 0.24) with
        {
            MonthByCurrency = [new CurrencyAmount("PLN", 240m), new CurrencyAmount("UAH", 7000m)],
        };
        var (_, body, _, _) = BriefWriter.Compose(facts);
        var flat = body.Replace('\u00a0', ' ');

        Assert.Contains("₴7 000 + 240 PLN", flat);
        Assert.DoesNotContain("7 240", flat);
        Assert.DoesNotContain("До цели", flat);
    }

    [Fact]
    public void A_forecast_counting_a_plan_in_another_currency_is_not_written_as_one_sum()
    {
        // Worked in hryvnia so far, a złoty shift still ahead: the forecast
        // adds the two, so it is left out rather than written with ₴.
        var mixed = Facts(earned: 3000) with
        {
            ProjectedMonth = 9000,
            MonthByCurrency = [new CurrencyAmount("", 3000m)],
            PlannedCurrencies = ["PLN"],
        };

        Assert.DoesNotContain("К концу месяца", BriefWriter.Compose(mixed).Body);

        // Worked and planned in złoty: the forecast is in złoty.
        var zloty = mixed with { MonthByCurrency = [new CurrencyAmount("PLN", 3000m)] };
        var body = BriefWriter.Compose(zloty).Body.Replace('\u00a0', ' ');

        Assert.Contains("около 9 000 PLN", body);
    }

    [Fact]
    public void A_goal_already_taken_is_said_plainly()
    {
        var (_, body, _, _) = BriefWriter.Compose(Facts(earned: 31000, goal: 30000, progress: 1.03));

        Assert.Contains("уже взята", body);
    }

    [Fact]
    public void A_streak_is_mentioned_only_once_it_is_a_streak()
    {
        Assert.DoesNotContain("Серия", BriefWriter.Compose(Facts(streak: 2)).Body);
        Assert.Contains("Серия: 4", BriefWriter.Compose(Facts(streak: 4)).Body);
    }

    [Fact]
    public void An_insight_wins_over_the_generic_advice()
    {
        var (_, _, tip, _) = BriefWriter.Compose(Facts(highlights: ["Пятницы платят на 24% больше"]));

        Assert.Equal("Пятницы платят на 24% больше", tip);
    }

    [Fact]
    public void Heavy_tips_earn_their_own_reminder()
    {
        var (_, _, tip, _) = BriefWriter.Compose(Facts(tipsShare: 0.25m));

        Assert.Contains("Чаевые", tip);
        Assert.Contains("25%", tip);
    }

    /// <summary>The first thing a new account is told.</summary>
    [Fact]
    public void An_empty_month_is_not_reported_as_three_zeros()
    {
        var (_, body, _, _) = BriefWriter.Compose(
            Facts(shift: null, earned: 0, shifts: 0, hours: 0));

        Assert.DoesNotContain("0 смен", body);
        Assert.Contains("ни одной", body);
    }

    [Fact]
    public void An_account_with_nothing_in_it_is_told_where_to_start()
    {
        var (_, _, tip, _) = BriefWriter.Compose(
            new BriefFacts(
                "2026-08-28", "Friday", null, null, null,
                0, 0, 0, null, null, 0, 0, 0, null, 0, null, null, []));

        Assert.Contains("Отметьте свои смены", tip);
    }

    [Fact]
    public void A_quiet_month_with_history_behind_it_still_gets_ordinary_advice()
    {
        // Nothing this month, but the app has seen work before: the "where to
        // start" line would be wrong, and patronising.
        var (_, _, tip, _) = BriefWriter.Compose(
            Facts(shift: null, earned: 0, shifts: 0, hours: 0));

        Assert.DoesNotContain("Отметьте свои смены", tip);
    }

    /// <summary>The interface has been bilingual since the phone learned Ukrainian.</summary>
    [Fact]
    public void The_brief_is_written_in_the_language_it_was_asked_for()
    {
        var (headline, body, tip, _) = BriefWriter.Compose(Facts(shift: null), "uk");

        Assert.Equal("Сьогодні вихідний", headline);
        Assert.Contains("Цього місяця", body);
        Assert.Contains("Вихідний", tip);
    }

    [Fact]
    public void A_working_day_names_the_shift_in_Ukrainian_too()
    {
        var (headline, _, _, _) = BriefWriter.Compose(Facts(), "uk");

        Assert.StartsWith("Сьогодні Бар", headline);
    }

    [Fact]
    public void An_unknown_language_reads_as_Russian_rather_than_as_nothing()
    {
        var (headline, _, _, _) = BriefWriter.Compose(Facts(shift: null), "fr");

        Assert.Equal("Сегодня выходной", headline);
    }

    [Fact]
    public void No_language_is_the_language_the_app_was_written_in()
    {
        Assert.Equal(
            BriefWriter.Compose(Facts(shift: null)).Headline,
            BriefWriter.Compose(Facts(shift: null), "ru").Headline);
    }

    [Fact]
    public void The_two_languages_do_not_quietly_produce_the_same_paragraph()
    {
        // A phrase somebody forgot to translate falls through as Russian and
        // is invisible in a screenshot; this catches the whole body at once.
        var ru = BriefWriter.Compose(Facts(goal: 20000, progress: 0.6));
        var uk = BriefWriter.Compose(Facts(goal: 20000, progress: 0.6), "uk");

        Assert.NotEqual(ru.Body, uk.Body);
        Assert.NotEqual(ru.Tip, uk.Tip);
    }
}
