using Shifter.Application.Common.Text;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Application.Features.Mail;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Telegram;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>Sums the server writes into sentences: each in the currency it was paid in, and two currencies never added into one figure.</summary>
public class MoneyInTextsTests
{
    private static string Flat(string text) => text.Replace(' ', ' ');

    private static PayPeriodDto Period(string place, string currency, decimal expected, DateOnly due)
        => new(1, place, "#000", due.AddDays(-30), due.AddDays(-1), due, expected, 0m, -expected, 40, "due", 0, currency: currency);

    private static LocationTotalDto Place(string name, string currency, decimal earned)
        => new(1, name, "#000", 8, earned, 1, 0m, 0m, 0m, 0m, 0m, 0m, earned, 0m, currency);

    private static DaysDto Range(decimal total, params LocationTotalDto[] places)
        => new(
            [], 8, 0, total, 0m, 0m, 0m, total, 0m, places.Length, 0, 0m, 0m, 0m, 0m,
            [], [], [], 0m, null, 0m, total, 0m,
            places.Select(place => place.currency).Where(code => code != "").Distinct().ToArray(),
            places, 0, 0m, 0, 0m, 0m, 0m, 0, null, [], []);

    private static readonly DateOnly Payday = new(2026, 12, 10);

    [Fact]
    public void The_nearest_payday_is_a_sum_per_currency()
    {
        var due = NextPayout.From(
            new ReconciliationDto(
                [
                    Period("Бар", "", 12_000m, Payday),
                    Period("Кафе", "UAH", 7_000m, Payday),
                    Period("Kraków", "PLN", 640m, Payday),
                    Period("Later", "PLN", 99m, Payday.AddDays(3)),
                ],
                [], 0m, 0m, []),
            Payday.AddDays(-2));

        Assert.NotNull(due);
        Assert.Equal(Payday, due.due_on);
        // The empty code is the app's own currency, the same as UAH, and the
        // złoty stand apart.
        Assert.Equal("₴19 000 + 640 PLN", Flat(Figures.Sums(due.amounts, MoneyStyle.Default)));
        Assert.True(due.owed);
    }

    [Fact]
    public void The_payday_push_groups_by_currency_in_the_device_language()
    {
        PayPeriodDto[] due = [Period("Бар", "", 12_000m, Payday), Period("Kraków", "PLN", 640.5m, Payday)];

        Assert.Equal("₴12 000 + 640,50 PLN", Flat(PushScheduler.PaydayAmount(due, "uk")));
        Assert.Equal("₴12,000 + 640.50 PLN", PushScheduler.PaydayAmount(due, "en"));
        Assert.Equal("640 PLN", Flat(PushScheduler.PaydayAmount([Period("Kraków", "PLN", 640m, Payday)], "ru")));
    }

    [Fact]
    public void A_range_in_one_foreign_currency_is_written_in_it()
    {
        var month = Range(1_495.5m, Place("Kraków", "PLN", 1_495.5m));

        Assert.Equal("1 495,50 PLN", Flat(RangeMoney.Earned(month, MoneyStyle.Default)));
    }

    [Fact]
    public void A_range_in_two_currencies_is_never_one_sum()
    {
        var month = Range(1_340m, Place("Бар", "", 1_100m), Place("Kraków", "PLN", 240m));

        var earned = Flat(RangeMoney.Earned(month, MoneyStyle.Default));

        Assert.Equal("₴1 100 + 240 PLN", earned);
        Assert.DoesNotContain("1 340", earned);
        Assert.Null(RangeMoney.PurseOf(month, MoneyStyle.Default));
    }

    [Fact]
    public void Only_a_range_in_the_same_one_currency_is_a_yardstick()
    {
        var hryvnia = Range(1_000m, Place("Бар", "", 1_000m));
        var zloty = Range(500m, Place("Kraków", "PLN", 500m));
        var both = Range(1_500m, Place("Бар", "", 1_000m), Place("Kraków", "PLN", 500m));
        var nothing = Range(0m);

        Assert.True(RangeMoney.Comparable(zloty, Range(300m, Place("Gdańsk", "pln", 300m))));
        Assert.True(RangeMoney.Comparable(hryvnia, nothing));
        Assert.False(RangeMoney.Comparable(zloty, hryvnia));
        Assert.False(RangeMoney.Comparable(hryvnia, both));
        Assert.False(RangeMoney.Comparable(both, both));
    }

    [Fact]
    public void The_weekly_push_has_no_trend_across_currencies()
    {
        var hryvnia = Range(1_000m, Place("Бар", "", 1_000m));
        var zloty = Range(500m, Place("Kraków", "PLN", 500m));
        var both = Range(1_500m, Place("Бар", "", 1_000m), Place("Kraków", "PLN", 500m));

        Assert.Equal(("₴1 000", " (+100%)"), Flatten(PushScheduler.WeekMoney(hryvnia, Range(500m, Place("Бар", "UAH", 500m)), "ru")));
        Assert.Equal(("₴1 000", ""), Flatten(PushScheduler.WeekMoney(hryvnia, zloty, "ru")));
        Assert.Equal(("₴1 000 + 500 PLN", ""), Flatten(PushScheduler.WeekMoney(both, hryvnia, "ru")));

        static (string, string) Flatten((string Earned, string Trend) week) => (Flat(week.Earned), week.Trend);
    }

    [Fact]
    public void The_goal_push_writes_the_target_in_the_device_language()
    {
        var (title, body) = GoalCelebrator.Cheer("uk", 105_000m, GoalPeriod.Month, "month");

        Assert.Equal("Мета досягнута 🎉", title);
        Assert.StartsWith("₴105 000 за", Flat(body));
        Assert.StartsWith("₴105,000 for the month", GoalCelebrator.Cheer("en", 105_000m, GoalPeriod.Month, "month").Body);
    }

    [Fact]
    public void A_letter_for_a_month_in_two_currencies_names_no_total_and_no_change()
    {
        var facts = new MonthlyLetter.Facts(
            "Ноябрь 2026", 16_240m, 50m, 24, 3, 9_000m, 12_000m, ("05.11", 16_000m), 0,
            null,
            [new CurrencyAmount("KZT", 16_000m), new CurrencyAmount("PLN", 240m)],
            [new CurrencyAmount("KZT", 0m), new CurrencyAmount("PLN", 50m)]);

        var html = Flat(MonthlyLetter.Html(
            facts,
            value => Figures.Money(value, MoneyStyle.Default),
            key => key,
            "https://x/stop",
            amounts => Figures.Sums(amounts, MoneyStyle.Default)));

        Assert.Contains("16 000 KZT + 240 PLN", html);
        Assert.Contains("50 PLN", html);
        Assert.DoesNotContain("16 240", html);
        Assert.DoesNotContain("Month before", html);
        Assert.DoesNotContain("Best day", html);
    }

    [Fact]
    public void A_letter_in_one_foreign_currency_is_written_in_it()
    {
        var facts = new MonthlyLetter.Facts("Ноябрь 2026", 410m, 50m, 12, 2, null, null, null, 0, "PLN");

        var html = Flat(MonthlyLetter.Html(
            facts, value => Figures.Money(value, facts.Currency, MoneyStyle.Default), key => key, "https://x/stop"));

        Assert.Contains("410 PLN", html);
        Assert.DoesNotContain("₴", html);
    }

    [Theory]
    [InlineData("uk", "uk")]
    [InlineData("uk-UA", "uk")]
    [InlineData("RU", "ru")]
    [InlineData("en-GB", "en")]
    [InlineData("pl", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_the_app_s_languages_are_taken(string? tag, string? expected)
        => Assert.Equal(expected, TelegramLanguage.Of(tag));
}
