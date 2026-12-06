using System.Text.RegularExpressions;

using Shifter.Application.Common.Text;
using Shifter.Application.Features.Assistant;
using Shifter.Application.Features.business.DTOs;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// The assistant writes in the language the page is read in. A person reading
/// the app in Ukrainian was answered in Russian, and handed a Russian letter
/// to send their employer about a raise.
/// </summary>
public class AssistantLanguageTests
{
    private static string Flat(string text) =>
        new(text.Select(character => char.IsWhiteSpace(character) ? ' ' : character).ToArray());

    /// <summary>Letters Ukrainian does not have: a sentence holding one is not Ukrainian.</summary>
    private static readonly Regex RussianOnly = new("[ыэъё]", RegexOptions.IgnoreCase);

    private static readonly MoneyStyle Uk = MoneyStyle.Default.In("uk");

    private static AssistantFacts Facts(string period = "грудень 2026", int? daysToPayday = 6) =>
        new(
            "2026-12-01", "2026-12-31", period,
            18_140m, 2_000m, 17_000m, 1_140m,
            14, 112, 161.96m,
            16_240m, 2_160m, 18_000m, 300m, 200m, 400m, 600m, 1_600m,
            150m, 100m, 4, 9,
            2_960m, "2026-12-05", "суботу", "п'ятницю", 640m, 11m, 17,
            [new AssistantPlace("Бар", 80, 12_000m, "UAH"), new AssistantPlace("Кафе", 32, 6_140m, "UAH")],
            15_000m,
            ["UAH"],
            daysToPayday,
            daysToPayday is null ? null : [new CurrencyAmount("UAH", 14_764m)]);

    [Theory]
    [InlineData("ua")]
    [InlineData("uk")]
    public void Ukrainian_is_read_from_either_code_clients_send(string code)
    {
        // The papers' pages and the phone sent the country code; it was read
        // as Russian.
        Assert.Equal("uk", Say.Known(code));
        Assert.Equal("ru", Say.Known("en"));
        Assert.Equal("ru", Say.Known(null));
    }

    [Theory]
    [InlineData("Скільки я заробив цього місяця?")]
    [InlineData("Скільки коштує моя година?")]
    [InlineData("А чайові?")]
    [InlineData("Який був найкращий день?")]
    [InlineData("Коли зарплата?")]
    [InlineData("Скільки податку?")]
    [InlineData("Переробки були?")]
    [InlineData("Скільки змін цього місяця?")]
    [InlineData("Де я заробляю більше?")]
    [InlineData("Скільки приніс відсоток з виторгу?")]
    public void Every_answer_in_ukrainian_is_ukrainian(string question)
    {
        var answer = AssistantWriter.Answer(question, Facts(), Uk, "uk");

        Assert.DoesNotMatch(RussianOnly, answer);
        Assert.DoesNotContain("заработано", answer);
        Assert.DoesNotContain("смен", answer);
    }

    [Fact]
    public void A_question_about_shifts_in_ukrainian_gets_the_answer_the_russian_one_gets()
    {
        // The stems were Russian only, so the Ukrainian question fell through
        // to the general «how much» answer.
        var ru = Flat(AssistantWriter.Answer("Сколько смен в этом месяце?", Facts("декабрь 2026"), MoneyStyle.Default, "ru"));
        var uk = Flat(AssistantWriter.Answer("Скільки змін цього місяця?", Facts(), Uk, "uk"));

        Assert.StartsWith("Смен за декабрь 2026 — 14", ru);
        Assert.StartsWith("Змін за грудень 2026 — 14", uk);
        Assert.Contains("Вихідних днів 17", uk);
    }

    [Fact]
    public void A_week_is_not_a_question_about_places()
    {
        // «де» (where) sits inside «тиждень»; read as a stem it sent every
        // question about a week to the list of places.
        var answer = AssistantWriter.Answer("Скільки я заробив за тиждень?", Facts("тиждень"), Uk, "uk");

        Assert.StartsWith("За тиждень зароблено", Flat(answer));
        Assert.DoesNotContain("За місцями", answer);
    }

    [Fact]
    public void A_question_about_places_in_ukrainian_lists_the_places()
    {
        var answer = AssistantWriter.Answer("Де я заробляю більше?", Facts(), Uk, "uk");

        Assert.StartsWith("За місцями: Бар", answer);
        Assert.Contains("за 80 год", Flat(answer));
    }

    [Fact]
    public void Payday_is_counted_in_ukrainian_days()
    {
        var answer = Flat(AssistantWriter.Answer("Коли прийдуть гроші?", Facts(daysToPayday: 2), Uk, "uk"));

        Assert.StartsWith("Найближчі гроші через 2 дні", answer);
    }

    [Fact]
    public void The_report_in_ukrainian_is_ukrainian()
    {
        var (summary, paragraphs) = AssistantWriter.Report(Facts(), Uk, "uk");

        Assert.StartsWith("За грудень 2026 —", summary);
        Assert.Contains("змін", summary);

        foreach (var text in paragraphs.Prepend(summary))
            Assert.DoesNotMatch(RussianOnly, text);

        Assert.Contains(paragraphs, paragraph => paragraph.StartsWith("Звідки гроші:"));
    }

    [Theory]
    [InlineData("How much did I earn this month?", "Сколько я заработал в этом месяце?")]
    [InlineData("How much is my hour worth?", "Сколько стоит мой час?")]
    [InlineData("When will the money come?", "Когда придут деньги?")]
    [InlineData("What was the best day?", "Какой был лучший день?")]
    [InlineData("How much did tips bring?", "Сколько принесли чаевые?")]
    [InlineData("Where did I earn more?", "Где я заработал больше?")]
    public void The_page_s_ready_questions_in_english_get_the_answer_the_russian_ones_get(string english, string russian)
    {
        // The web page offers its ready questions in the reader's language;
        // in English every one of them fell through to the general answer.
        var facts = Facts("декабрь 2026");

        Assert.Equal(
            AssistantWriter.Answer(russian, facts, MoneyStyle.Default),
            AssistantWriter.Answer(english, facts, MoneyStyle.Default));
    }

    [Theory]
    [InlineData("Скільки я зазвичай заробляю?", "uk")]
    [InlineData("Сколько я случайно заработал?", "ru")]
    public void A_word_with_tea_inside_is_not_a_question_about_tips(string question, string lang)
    {
        // «чай» read as a stem sits inside «зазвичай» and «случайно».
        var style = lang == "uk" ? Uk : MoneyStyle.Default;
        var asked = AssistantWriter.Answer(question, Facts(), style, lang);
        var general = AssistantWriter.Answer(lang == "uk" ? "Скільки я заробив?" : "Сколько я заработал?", Facts(), style, lang);

        Assert.Equal(general, asked);
    }

    [Fact]
    public void Russian_stays_russian()
    {
        var answer = Flat(AssistantWriter.Answer("сколько я заработал?", Facts("декабрь 2026"), MoneyStyle.Default));

        Assert.StartsWith("За декабрь 2026 заработано", answer);
        Assert.Contains("14 смен", answer);
    }

    // ==== The case for a raise ====

    private static LocationTotalDto Total(int id, string name, double hours, decimal earned, int days)
        => new(id, name, "#4488CC", hours, earned, days, 0m, 0m, 0m, 0m, earned / (decimal)hours, 0m, earned, 0m, string.Empty);

    [Fact]
    public void The_letter_about_a_raise_is_written_in_ukrainian()
    {
        RaiseCaseDto answer = RaiseCase.Build(
            new Location { Id = 1, UserId = Build.UserId, Name = "Бар" },
            Total(1, "Бар", 400, 80_000m, 50),
            [Total(1, "Бар", 400, 80_000m, 50), Total(2, "Кафе", 100, 26_000m, 12)],
            [],
            monthsHere: 14,
            coversTaken: 3,
            new DateOnly(2026, 8, 28),
            "uk");

        Assert.True(answer.worth_asking);
        Assert.StartsWith("Добрий день! Хотів(ла) б обговорити перегляд ставки.", answer.message);
        Assert.Contains("ставка не змінювалася за всі 14 місяців роботи тут", answer.points);
        Assert.Contains("ви закрили 3 зміни за інших", answer.points);
        Assert.Contains("50 змін і 400 годин тут", answer.points);

        foreach (var text in answer.points.Append(answer.message!))
            Assert.DoesNotMatch(RussianOnly, text);
    }

    [Fact]
    public void Why_a_case_is_thin_is_said_in_ukrainian()
    {
        RaiseCaseDto answer = RaiseCase.Build(
            new Location { Id = 1, UserId = Build.UserId, Name = "Бар" },
            Total(1, "Бар", 60, 12_000m, 8),
            [],
            [],
            monthsHere: 1,
            coversTaken: 0,
            new DateOnly(2026, 8, 28),
            "uk");

        Assert.StartsWith("Ви тут менше 3 місяців.", answer.weakness);
    }
}
