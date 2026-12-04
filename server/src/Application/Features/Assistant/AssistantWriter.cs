using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Assistant;

/// <summary>The assistant without a model behind it.</summary>
public static class AssistantWriter
{
    private static string Hours(double value) => $"{Figures.Hours(value)} ч";

    /// <summary>A plain count, grouped the way the money beside it is.</summary>
    public static string Count(double value) => Figures.Count(value);

    /// <summary>"1 смена", "2 смены", "5 смен".</summary>
    private static string Shifts(int count) =>
        $"{count} {Telegram.TelegramCommands.Plural(count, "смена", "смены", "смен")}";

    /// <summary>A plain reply to a plain question, from figures we counted.</summary>
    public static string Answer(string question, AssistantFacts facts, MoneyStyle? style = null)
    {
        style ??= MoneyStyle.Default;

        var text = question.ToLowerInvariant();

        bool Asks(params string[] words) => words.Any(text.Contains);

        // Two currencies cannot be added into one sentence. Saying "22 010"
        // when part of it is zloty is the same lie as printing zloty with a
        // hryvnia mark, and here it would be said out loud with confidence.
        if (PurseOf(facts, style) is not Purse purse)
            return Asks("где", "мест", "заведен")
                ? Places(facts, style)
                : $"За {facts.Period} деньги пришли в разных валютах "
                  + $"({string.Join(", ", Codes(facts, style))}), поэтому одной суммой их не назвать. "
                  + Places(facts, style)
                  + " Пересчёт в одну валюту — на странице статистики, там же виден курс.";

        // One currency, and every sum below is written in it: złoty with
        // their own code, not a hryvnia mark.
        string Money(decimal value) => purse.Of(value);

        // First, because "в какой день лучше чай" contains both "лучш" and
        // "чай" and would otherwise be answered with the best day's takings.
        if (Asks("чаев", "чай", "типс") && Asks("какой день", "день недели", "лучш", "когда"))
            return facts.BestTipWeekday is null
                ? "Чаевые пока не отмечены ни на одном дне, так что и сравнивать нечего."
                : $"Лучше всего платят в {facts.BestTipWeekday} — в среднем {Money(facts.BestTipAverage)} "
                  + "за такой день.";

        if (Asks("лучш", "самый денежн", "рекорд"))
            return facts.BestDayDate is null
                ? "Пока нет ни одного отработанного дня, так что и лучшего нет."
                : $"Лучший день — {Said(facts.BestDayDate)}: {Money(facts.BestDayAmount)}. "
                  + $"Это {Share(facts.BestDayAmount, facts.Earned)} от всего заработка за {facts.Period}.";

        // Under an hour there is no hour to price. The web pages settled this
        // the same way after a shift closed at fifty seconds priced the hour
        // at −₴3 805; the assistant was still saying it out loud.
        if (Asks("час", "почас", "в час"))
            return facts.Hours < 1
                ? "За этот период отработанного часа не набралось, так что и ставки в час не выходит."
                : $"Ваш час стоит {Money(facts.PerHour)}: {Money(facts.Earned)} за {Hours(facts.Hours)}."
                  + (facts.NightHours > 0 ? $" Из них {Hours(facts.NightHours)} — ночные." : "");

        if (Asks("чаев", "чай", "типс"))
            return facts.TipsEarned <= 0
                ? "Чаевые за этот период не отмечены."
                : $"Чаевых {Money(facts.TipsEarned)} — {Share(facts.TipsEarned, facts.Earned)} от заработка."
                  + (facts.TipOut > 0 ? $" Из них {Money(facts.TipOut)} ушло персоналу." : "");

        if (Asks("процент", "выручк"))
            return facts.RevenueEarned <= 0
                ? "Процент от выручки за этот период ничего не принёс — либо его нет в шаблонах, либо выручка не записана."
                : $"Процент принёс {Money(facts.RevenueEarned)} с выручки {Money(facts.RevenueCounted)}. "
                  + $"Это {Share(facts.RevenueEarned, facts.Earned)} от всего заработка.";

        // "когда зарплата" is about the date; "какая зарплата" is about the
        // figure and falls through to the earnings answer below.
        if ((Asks("когда") && Asks("зарплат", "деньги", "аванс", "придут")) || Asks("выплат"))
            return facts.DaysToPayday is not int wait
                ? "Сверка выплат молчит: либо всё уже выплачено, либо у мест не задан день зарплаты."
                : wait == 0
                    ? $"Деньги должны прийти сегодня{(Owed(facts) ? $" — {purse.Sums(facts.PaydayAmounts!)}" : "")}."
                    : $"Ближайшие деньги через {wait} {Telegram.TelegramCommands.Plural(wait, "день", "дня", "дней")}"
                      + (Owed(facts) ? $" — {purse.Sums(facts.PaydayAmounts!)}." : ".");

        if (Asks("налог", "на руки", "нетто"))
            return facts.Tax <= 0
                ? $"Налог нигде не удерживался, так что на руки — все {Money(facts.Earned)}."
                : $"Удержано налога {Money(facts.Tax)}, на руки выходит {Money(facts.Net)}.";

        if (Asks("перераб", "сверхуроч"))
            return facts.OvertimeHours <= 0
                ? "Переработок за этот период не было."
                : $"Переработки: {Hours(facts.OvertimeHours)}, и они добавили {Money(facts.OvertimeEarned)}.";

        if (Asks("сколько смен", "смен ", "смены"))
            return $"Смен за {facts.Period} — {facts.Shifts}, часов {Hours(facts.Hours)}. "
                   + $"Выходных дней {facts.DaysOff}.";

        if (Asks("где", "мест", "заведен"))
            return facts.Places.Length == 0
                ? "Ни одна смена за этот период не привязана к месту работы."
                : Places(facts, style);

        // The default is the question people ask most: how much.
        var change = Change(facts, purse);

        // A period with nothing in it is a sentence, not a row of zeros.
        if (facts.Shifts == 0)
            return facts.Planned > 0
                ? $"За {facts.Period} отработанных смен нет — в плане {Money(facts.Planned)}."
                : $"За {facts.Period} отработанных смен нет.";

        return $"За {facts.Period} заработано {Money(facts.Earned)} — {Shifts(facts.Shifts)}, {Hours(facts.Hours)}"
               + (facts.Hours < 1 ? "." : $", по {Money(facts.PerHour)} в час.")
               + (change is null ? "" : $" {change}")
               + (facts.Planned > 0 ? $" Ещё {Money(facts.Planned)} в плане." : "");
    }

    /// <summary>The report's own prose, when no model dresses it.</summary>
    public static (string Summary, string[] Paragraphs) Report(AssistantFacts facts, MoneyStyle? style = null)
    {
        style ??= MoneyStyle.Default;

        // Two currencies: no total, no rate and no split by source, each of
        // which would add złoty to hryvnia. What is left is honest: the shifts,
        // the hours and every place in its own money.
        if (PurseOf(facts, style) is not Purse purse) return Mixed(facts, style);

        string Money(decimal value) => purse.Of(value);

        var summary = facts.Shifts == 0
            ? $"За {facts.Period} отработанных смен не было."
            : $"За {facts.Period} — {Money(facts.Earned)} за {Shifts(facts.Shifts)} и {Hours(facts.Hours)}"
              + (facts.Hours < 1 ? "." : $", по {Money(facts.PerHour)} в час.");

        var paragraphs = new List<string>();

        if (facts.Shifts == 0)
        {
            paragraphs.Add(
                facts.Planned > 0
                    ? $"В плане на этот период {Money(facts.Planned)} — смены есть, но ни одна ещё не отмечена как отработанная."
                    : "Ни одной смены на этот период не поставлено.");

            return (summary, paragraphs.ToArray());
        }

        var sources = new List<string>();

        if (facts.ShiftsEarned - facts.RevenueEarned > 0)
            sources.Add($"ставка — {Money(facts.ShiftsEarned - facts.RevenueEarned)}");
        if (facts.RevenueEarned > 0)
            sources.Add($"процент — {Money(facts.RevenueEarned)} с выручки {Money(facts.RevenueCounted)}");
        if (facts.PeriodEarned > 0) sources.Add($"оклад — {Money(facts.PeriodEarned)}");
        if (facts.OvertimeEarned > 0) sources.Add($"переработки — {Money(facts.OvertimeEarned)}");
        if (facts.PremiumEarned > 0) sources.Add($"надбавки — {Money(facts.PremiumEarned)}");
        if (facts.SalesEarned > 0) sources.Add($"продажи — {Money(facts.SalesEarned)}");
        if (facts.TipsEarned > 0) sources.Add($"чаевые — {Money(facts.TipsEarned)}");

        paragraphs.Add("Откуда деньги: " + string.Join("; ", sources) + ".");

        if (facts.TipOut > 0 || facts.Deductions > 0)
        {
            var cuts = new List<string>();

            if (facts.TipOut > 0) cuts.Add($"{Money(facts.TipOut)} отдано персоналу");
            if (facts.Deductions > 0) cuts.Add($"{Money(facts.Deductions)} удержано");

            paragraphs.Add("Из этого " + string.Join(" и ", cuts) + ".");
        }

        if (facts.Tax > 0)
            paragraphs.Add($"Налог {Money(facts.Tax)} — на руки остаётся {Money(facts.Net)}.");

        if (facts.BestDayDate is not null)
            paragraphs.Add(
                $"Самый денежный день — {Said(facts.BestDayDate)}, {Money(facts.BestDayAmount)}."
                + (facts.BusiestWeekday is null ? "" : $" Чаще всего вы выходили в {facts.BusiestWeekday}.")
                + (facts.LongestShiftHours > 0 ? $" Самая длинная смена — {Hours((double)facts.LongestShiftHours)}." : ""));

        if (facts.Places.Length > 1)
            paragraphs.Add("По местам: "
                + string.Join(", ", facts.Places
                    .OrderByDescending(place => place.Earned)
                    .Select(place => $"{place.Name} — {Amount(place, style)}"))
                + ".");

        var change = Change(facts, purse);

        if (change is not null) paragraphs.Add(change);

        if (facts.NightHours > 0)
            paragraphs.Add($"Ночных часов {Hours(facts.NightHours)}"
                + (facts.PremiumEarned > 0 ? $", и надбавка за них — {Money(facts.PremiumEarned)}." : "."));

        return (summary, paragraphs.ToArray());
    }

    /// <summary>The report of a period paid in more than one currency.</summary>
    private static (string Summary, string[] Paragraphs) Mixed(AssistantFacts facts, MoneyStyle style)
    {
        var summary = $"За {facts.Period} — {Shifts(facts.Shifts)} и {Hours(facts.Hours)}. "
                      + $"Деньги пришли в разных валютах ({string.Join(", ", Codes(facts, style))}), поэтому одной суммой их не назвать.";

        var paragraphs = new List<string> { Places(facts, style) };

        if (facts.BusiestWeekday is not null || facts.LongestShiftHours > 0)
            paragraphs.Add(
                ((facts.BusiestWeekday is null ? "" : $"Чаще всего вы выходили в {facts.BusiestWeekday}. ")
                 + (facts.LongestShiftHours > 0 ? $"Самая длинная смена — {Hours((double)facts.LongestShiftHours)}." : ""))
                .Trim());

        if (facts.NightHours > 0) paragraphs.Add($"Ночных часов {Hours(facts.NightHours)}.");

        paragraphs.Add("Пересчёт в одну валюту — на странице статистики, там же виден курс.");

        return (summary, paragraphs.ToArray());
    }

    /// <summary>The currencies a period was paid in, a place with none set read as the person's own.</summary>
    public static string[] Codes(AssistantFacts facts, MoneyStyle style)
        => Purse.Codes(style, facts.Places.Select(place => place.Currency).Concat(facts.Currencies));

    /// <summary>The purse every sum of the period is written with, or null where the period was paid in more than one currency.</summary>
    public static Purse? PurseOf(AssistantFacts facts, MoneyStyle style)
        => Purse.For(style, facts.Places.Select(place => place.Currency).Concat(facts.Currencies));

    /// <summary>Whether money is owed on the next payday.</summary>
    private static bool Owed(AssistantFacts facts) => facts.PaydayAmounts?.Any(amount => amount.Amount > 0m) == true;

    /// <summary>A place's earnings in its own currency.</summary>
    private static string Amount(AssistantPlace place, MoneyStyle style) => Figures.Money(place.Earned, place.Currency, style);

    /// <summary>The places, biggest first. The only honest shape when currencies differ.</summary>
    private static string Places(AssistantFacts facts, MoneyStyle style) =>
        facts.Places.Length == 0
            ? "Ни одна смена не привязана к месту работы."
            : "По местам: "
              + string.Join(", ", facts.Places
                  .OrderByDescending(place => place.Earned)
                  .Select(place => $"{place.Name} — {Amount(place, style)} за {Hours(place.Hours)}"))
              + ".";

    /// <summary>How this period sits against the one before it, when both exist.</summary>
    private static string? Change(AssistantFacts facts, Purse purse)
    {
        if (facts.PreviousEarned <= 0 || facts.Earned <= 0) return null;

        var delta = (double)((facts.Earned - facts.PreviousEarned) / facts.PreviousEarned) * 100;

        if (Math.Abs(delta) < 3) return "Это почти столько же, сколько в прошлый такой же период.";

        return delta > 0
            ? $"Это на {Math.Round(delta)}% больше, чем в прошлый такой же период ({purse.Of(facts.PreviousEarned)})."
            : $"Это на {Math.Round(-delta)}% меньше, чем в прошлый такой же период ({purse.Of(facts.PreviousEarned)}).";
    }

    private static string Share(decimal part, decimal whole) =>
        whole <= 0 ? "неизвестную долю" : $"{Math.Round(part / whole * 100)}%";

    private static string Said(string date)
    {
        if (!DateOnly.TryParse(date, out var parsed)) return date;

        string[] months =
        [
            "января", "февраля", "марта", "апреля", "мая", "июня",
            "июля", "августа", "сентября", "октября", "ноября", "декабря",
        ];

        return $"{parsed.Day} {months[parsed.Month - 1]}";
    }
}
