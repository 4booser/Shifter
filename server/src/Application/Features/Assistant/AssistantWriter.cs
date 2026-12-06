using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Assistant;

/// <summary>The assistant without a model behind it, in Russian or in Ukrainian.</summary>
public static class AssistantWriter
{
    private static string Hours(double value, Say say) => $"{Figures.Hours(value)} {say.Of("ч", "год")}";

    /// <summary>A plain count, grouped the way the money beside it is.</summary>
    public static string Count(double value) => Figures.Count(value);

    /// <summary>"1 смена", "2 смены", "5 смен"; "1 зміна", "2 зміни", "5 змін".</summary>
    private static string Shifts(int count, Say say) =>
        $"{count} {say.Word(count, ("смена", "смены", "смен"), ("зміна", "зміни", "змін"))}";

    /// <summary>
    /// What a question is about, read from the stems of both languages, and
    /// of English for somebody whose app speaks it: the answer is still in
    /// Russian, but to the question they asked. Short words are matched whole: «де» (where) sits inside «тиждень»
    /// and «день», and a question about a week is not one about places.
    /// </summary>
    private sealed class Question(string text)
    {
        private readonly string _text = text.ToLowerInvariant();

        private readonly HashSet<string> _words = text.ToLowerInvariant()
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet();

        private static readonly char[] Separators = [.. " \t\n\r.,!?;:—–-«»\"'()"];

        public bool Asks(params string[] stems) => stems.Any(_text.Contains);

        public bool Says(params string[] words) => words.Any(_words.Contains);

        public bool AboutPlaces => Asks("где", "мест", "заведен", "місц", "заклад", "venue") || Says("де", "where");
    }

    /// <summary>A plain reply to a plain question, from figures we counted.</summary>
    public static string Answer(string question, AssistantFacts facts, MoneyStyle? style = null, string? lang = null)
    {
        style ??= MoneyStyle.Default;

        var say = Say.In(lang);
        var asked = new Question(question);

        bool Asks(params string[] words) => asked.Asks(words);

        // Two currencies cannot be added into one sentence. Saying "22 010"
        // when part of it is zloty is the same lie as printing zloty with a
        // hryvnia mark, and here it would be said out loud with confidence.
        if (PurseOf(facts, style) is not Purse purse)
            return asked.AboutPlaces
                ? Places(facts, style, say)
                : say.Of(
                      $"За {facts.Period} деньги пришли в разных валютах "
                      + $"({string.Join(", ", Codes(facts, style))}), поэтому одной суммой их не назвать. ",
                      $"За {facts.Period} гроші прийшли в різних валютах "
                      + $"({string.Join(", ", Codes(facts, style))}), тому однією сумою їх не назвати. ")
                  + Places(facts, style, say)
                  + say.Of(
                      " Пересчёт в одну валюту — на странице статистики, там же виден курс.",
                      " Перерахунок у одну валюту — на сторінці статистики, там же видно курс.");

        // One currency, and every sum below is written in it: złoty with
        // their own code, not a hryvnia mark.
        string Money(decimal value) => purse.Of(value);

        // «чай» is matched whole: as a stem it sits inside «зазвичай», «звичайно»
        // and «случайно», and a question about a usual shift got the tips.
        bool AboutTips() => Asks("чаев", "чайов", "типс") || asked.Says("чай", "чаї", "tip", "tips");

        // First, because "в какой день лучше чай" contains both "лучш" and
        // "чай" and would otherwise be answered with the best day's takings.
        if (AboutTips() && (Asks("какой день", "день недели", "лучш", "когда", "який день", "день тижня", "кращ", "which day", "best")
                            || asked.Says("коли", "when")))
            return facts.BestTipWeekday is null
                ? say.Of(
                    "Чаевые пока не отмечены ни на одном дне, так что и сравнивать нечего.",
                    "Чайові поки не позначені в жодному дні, тож і порівнювати нічого.")
                : say.Of(
                    $"Лучше всего платят в {facts.BestTipWeekday} — в среднем {Money(facts.BestTipAverage)} за такой день.",
                    $"Найкраще платять у {facts.BestTipWeekday} — в середньому {Money(facts.BestTipAverage)} за такий день.");

        if (Asks("лучш", "самый денежн", "рекорд", "кращ", "найприбутков", "best", "record"))
            return facts.BestDayDate is null
                ? say.Of(
                    "Пока нет ни одного отработанного дня, так что и лучшего нет.",
                    "Поки немає жодного відпрацьованого дня, тож і найкращого немає.")
                : say.Of(
                    $"Лучший день — {Said(facts.BestDayDate, say)}: {Money(facts.BestDayAmount)}. "
                    + $"Это {Share(facts.BestDayAmount, facts.Earned, say)} от всего заработка за {facts.Period}.",
                    $"Найкращий день — {Said(facts.BestDayDate, say)}: {Money(facts.BestDayAmount)}. "
                    + $"Це {Share(facts.BestDayAmount, facts.Earned, say)} від усього заробітку за {facts.Period}.");

        // Under an hour there is no hour to price. The web pages settled this
        // the same way after a shift closed at fifty seconds priced the hour
        // at −₴3 805; the assistant was still saying it out loud.
        if (Asks("час", "почас", "в час", "годин", "погодин", "hour"))
            return facts.Hours < 1
                ? say.Of(
                    "За этот период отработанного часа не набралось, так что и ставки в час не выходит.",
                    "За цей період не набралося жодної відпрацьованої години, тож і ставки за годину не виходить.")
                : say.Of(
                      $"Ваш час стоит {Money(facts.PerHour)}: {Money(facts.Earned)} за {Hours(facts.Hours, say)}.",
                      $"Ваша година коштує {Money(facts.PerHour)}: {Money(facts.Earned)} за {Hours(facts.Hours, say)}.")
                  + (facts.NightHours > 0
                      ? say.Of($" Из них {Hours(facts.NightHours, say)} — ночные.", $" З них {Hours(facts.NightHours, say)} — нічні.")
                      : "");

        if (AboutTips())
            return facts.TipsEarned <= 0
                ? say.Of("Чаевые за этот период не отмечены.", "Чайові за цей період не позначені.")
                : say.Of(
                      $"Чаевых {Money(facts.TipsEarned)} — {Share(facts.TipsEarned, facts.Earned, say)} от заработка.",
                      $"Чайових {Money(facts.TipsEarned)} — {Share(facts.TipsEarned, facts.Earned, say)} від заробітку.")
                  + (facts.TipOut > 0
                      ? say.Of($" Из них {Money(facts.TipOut)} ушло персоналу.", $" З них {Money(facts.TipOut)} пішло персоналу.")
                      : "");

        if (Asks("процент", "выручк", "виторг", "відсот", "percent", "revenue"))
            return facts.RevenueEarned <= 0
                ? say.Of(
                    "Процент от выручки за этот период ничего не принёс — либо его нет в шаблонах, либо выручка не записана.",
                    "Відсоток від виторгу за цей період нічого не приніс — або його немає в шаблонах, або виторг не записано.")
                : say.Of(
                    $"Процент принёс {Money(facts.RevenueEarned)} с выручки {Money(facts.RevenueCounted)}. "
                    + $"Это {Share(facts.RevenueEarned, facts.Earned, say)} от всего заработка.",
                    $"Відсоток приніс {Money(facts.RevenueEarned)} з виторгу {Money(facts.RevenueCounted)}. "
                    + $"Це {Share(facts.RevenueEarned, facts.Earned, say)} від усього заробітку.");

        // "когда зарплата" is about the date; "какая зарплата" is about the
        // figure and falls through to the earnings answer below.
        if (((Asks("когда") || asked.Says("коли", "when")) && Asks("зарплат", "деньги", "аванс", "придут", "гроші", "прийд", "money", "paid", "salary"))
            || Asks("выплат", "виплат", "payout", "payday"))
            return facts.DaysToPayday is not int wait
                ? say.Of(
                    "Сверка выплат молчит: либо всё уже выплачено, либо у мест не задан день зарплаты.",
                    "Звірка виплат мовчить: або все вже виплачено, або для місць не задано день зарплати.")
                : wait == 0
                    ? say.Of("Деньги должны прийти сегодня", "Гроші мають прийти сьогодні")
                      + (Owed(facts) ? $" — {purse.Sums(facts.PaydayAmounts!)}" : "") + "."
                    : say.Of("Ближайшие деньги через ", "Найближчі гроші через ")
                      + $"{wait} {say.Word(wait, ("день", "дня", "дней"), ("день", "дні", "днів"))}"
                      + (Owed(facts) ? $" — {purse.Sums(facts.PaydayAmounts!)}." : ".");

        if (Asks("налог", "на руки", "нетто", "податк", "податок", "tax", "take-home"))
            return facts.Tax <= 0
                ? say.Of(
                    $"Налог нигде не удерживался, так что на руки — все {Money(facts.Earned)}.",
                    $"Податок ніде не утримувався, тож на руки — усі {Money(facts.Earned)}.")
                : say.Of(
                    $"Удержано налога {Money(facts.Tax)}, на руки выходит {Money(facts.Net)}.",
                    $"Утримано податку {Money(facts.Tax)}, на руки виходить {Money(facts.Net)}.");

        if (Asks("перераб", "сверхуроч", "переробк", "понаднормов", "overtime"))
            return facts.OvertimeHours <= 0
                ? say.Of("Переработок за этот период не было.", "Переробок за цей період не було.")
                : say.Of(
                    $"Переработки: {Hours(facts.OvertimeHours, say)}, и они добавили {Money(facts.OvertimeEarned)}.",
                    $"Переробки: {Hours(facts.OvertimeHours, say)}, і вони додали {Money(facts.OvertimeEarned)}.");

        if (Asks("сколько смен", "смен ", "смены", "скільки змін", "змін ", "зміни", "shifts"))
            return say.Of(
                $"Смен за {facts.Period} — {facts.Shifts}, часов {Hours(facts.Hours, say)}. "
                + $"Выходных дней {facts.DaysOff}.",
                $"Змін за {facts.Period} — {facts.Shifts}, годин {Hours(facts.Hours, say)}. "
                + $"Вихідних днів {facts.DaysOff}.");

        if (asked.AboutPlaces)
            return facts.Places.Length == 0
                ? say.Of(
                    "Ни одна смена за этот период не привязана к месту работы.",
                    "Жодна зміна за цей період не прив'язана до місця роботи.")
                : Places(facts, style, say);

        // The default is the question people ask most: how much.
        var change = Change(facts, purse, say);

        // A period with nothing in it is a sentence, not a row of zeros.
        if (facts.Shifts == 0)
            return facts.Planned > 0
                ? say.Of(
                    $"За {facts.Period} отработанных смен нет — в плане {Money(facts.Planned)}.",
                    $"За {facts.Period} відпрацьованих змін немає — у плані {Money(facts.Planned)}.")
                : say.Of($"За {facts.Period} отработанных смен нет.", $"За {facts.Period} відпрацьованих змін немає.");

        return say.Of(
                   $"За {facts.Period} заработано {Money(facts.Earned)} — {Shifts(facts.Shifts, say)}, {Hours(facts.Hours, say)}",
                   $"За {facts.Period} зароблено {Money(facts.Earned)} — {Shifts(facts.Shifts, say)}, {Hours(facts.Hours, say)}")
               + (facts.Hours < 1
                   ? "."
                   : say.Of($", по {Money(facts.PerHour)} в час.", $", по {Money(facts.PerHour)} за годину."))
               + (change is null ? "" : $" {change}")
               + (facts.Planned > 0
                   ? say.Of($" Ещё {Money(facts.Planned)} в плане.", $" Ще {Money(facts.Planned)} у плані.")
                   : "");
    }

    /// <summary>The report's own prose, when no model dresses it.</summary>
    public static (string Summary, string[] Paragraphs) Report(
        AssistantFacts facts, MoneyStyle? style = null, string? lang = null)
    {
        style ??= MoneyStyle.Default;

        var say = Say.In(lang);

        // Two currencies: no total, no rate and no split by source, each of
        // which would add złoty to hryvnia. What is left is honest: the shifts,
        // the hours and every place in its own money.
        if (PurseOf(facts, style) is not Purse purse) return Mixed(facts, style, say);

        string Money(decimal value) => purse.Of(value);

        var summary = facts.Shifts == 0
            ? say.Of($"За {facts.Period} отработанных смен не было.", $"За {facts.Period} відпрацьованих змін не було.")
            : say.Of(
                  $"За {facts.Period} — {Money(facts.Earned)} за {Shifts(facts.Shifts, say)} и {Hours(facts.Hours, say)}",
                  $"За {facts.Period} — {Money(facts.Earned)} за {Shifts(facts.Shifts, say)} і {Hours(facts.Hours, say)}")
              + (facts.Hours < 1
                  ? "."
                  : say.Of($", по {Money(facts.PerHour)} в час.", $", по {Money(facts.PerHour)} за годину."));

        var paragraphs = new List<string>();

        if (facts.Shifts == 0)
        {
            paragraphs.Add(
                facts.Planned > 0
                    ? say.Of(
                        $"В плане на этот период {Money(facts.Planned)} — смены есть, но ни одна ещё не отмечена как отработанная.",
                        $"У плані на цей період {Money(facts.Planned)} — зміни є, але жодна ще не позначена як відпрацьована.")
                    : say.Of(
                        "Ни одной смены на этот период не поставлено.",
                        "Жодної зміни на цей період не поставлено."));

            return (summary, paragraphs.ToArray());
        }

        var sources = new List<string>();

        if (facts.ShiftsEarned - facts.RevenueEarned > 0)
            sources.Add($"{say.Of("ставка", "ставка")} — {Money(facts.ShiftsEarned - facts.RevenueEarned)}");
        if (facts.RevenueEarned > 0)
            sources.Add(say.Of(
                $"процент — {Money(facts.RevenueEarned)} с выручки {Money(facts.RevenueCounted)}",
                $"відсоток — {Money(facts.RevenueEarned)} з виторгу {Money(facts.RevenueCounted)}"));
        if (facts.PeriodEarned > 0) sources.Add($"{say.Of("оклад", "оклад")} — {Money(facts.PeriodEarned)}");
        if (facts.OvertimeEarned > 0) sources.Add($"{say.Of("переработки", "переробки")} — {Money(facts.OvertimeEarned)}");
        if (facts.PremiumEarned > 0) sources.Add($"{say.Of("надбавки", "надбавки")} — {Money(facts.PremiumEarned)}");
        if (facts.SalesEarned > 0) sources.Add($"{say.Of("продажи", "продажі")} — {Money(facts.SalesEarned)}");
        if (facts.TipsEarned > 0) sources.Add($"{say.Of("чаевые", "чайові")} — {Money(facts.TipsEarned)}");

        paragraphs.Add(say.Of("Откуда деньги: ", "Звідки гроші: ") + string.Join("; ", sources) + ".");

        if (facts.TipOut > 0 || facts.Deductions > 0)
        {
            var cuts = new List<string>();

            if (facts.TipOut > 0) cuts.Add(say.Of($"{Money(facts.TipOut)} отдано персоналу", $"{Money(facts.TipOut)} віддано персоналу"));
            if (facts.Deductions > 0) cuts.Add(say.Of($"{Money(facts.Deductions)} удержано", $"{Money(facts.Deductions)} утримано"));

            paragraphs.Add(say.Of("Из этого ", "З цього ") + string.Join(say.Of(" и ", " і "), cuts) + ".");
        }

        if (facts.Tax > 0)
            paragraphs.Add(say.Of(
                $"Налог {Money(facts.Tax)} — на руки остаётся {Money(facts.Net)}.",
                $"Податок {Money(facts.Tax)} — на руки лишається {Money(facts.Net)}."));

        if (facts.BestDayDate is not null)
            paragraphs.Add(
                say.Of(
                    $"Самый денежный день — {Said(facts.BestDayDate, say)}, {Money(facts.BestDayAmount)}.",
                    $"Найприбутковіший день — {Said(facts.BestDayDate, say)}, {Money(facts.BestDayAmount)}.")
                + Busiest(facts, say)
                + Longest(facts, say));

        if (facts.Places.Length > 1)
            paragraphs.Add(say.Of("По местам: ", "За місцями: ")
                + string.Join(", ", facts.Places
                    .OrderByDescending(place => place.Earned)
                    .Select(place => $"{place.Name} — {Amount(place, style)}"))
                + ".");

        var change = Change(facts, purse, say);

        if (change is not null) paragraphs.Add(change);

        if (facts.NightHours > 0)
            paragraphs.Add(say.Of($"Ночных часов {Hours(facts.NightHours, say)}", $"Нічних годин {Hours(facts.NightHours, say)}")
                + (facts.PremiumEarned > 0
                    ? say.Of($", и надбавка за них — {Money(facts.PremiumEarned)}.", $", і надбавка за них — {Money(facts.PremiumEarned)}.")
                    : "."));

        return (summary, paragraphs.ToArray());
    }

    /// <summary>" Чаще всего вы выходили в пятницу.", or nothing where no weekday stands out.</summary>
    private static string Busiest(AssistantFacts facts, Say say) =>
        facts.BusiestWeekday is null
            ? ""
            : say.Of(
                $" Чаще всего вы выходили в {facts.BusiestWeekday}.",
                $" Найчастіше ви виходили у {facts.BusiestWeekday}.");

    private static string Longest(AssistantFacts facts, Say say) =>
        facts.LongestShiftHours > 0
            ? say.Of(
                $" Самая длинная смена — {Hours((double)facts.LongestShiftHours, say)}.",
                $" Найдовша зміна — {Hours((double)facts.LongestShiftHours, say)}.")
            : "";

    /// <summary>The report of a period paid in more than one currency.</summary>
    private static (string Summary, string[] Paragraphs) Mixed(AssistantFacts facts, MoneyStyle style, Say say)
    {
        var summary = say.Of(
            $"За {facts.Period} — {Shifts(facts.Shifts, say)} и {Hours(facts.Hours, say)}. "
            + $"Деньги пришли в разных валютах ({string.Join(", ", Codes(facts, style))}), поэтому одной суммой их не назвать.",
            $"За {facts.Period} — {Shifts(facts.Shifts, say)} і {Hours(facts.Hours, say)}. "
            + $"Гроші прийшли в різних валютах ({string.Join(", ", Codes(facts, style))}), тому однією сумою їх не назвати.");

        var paragraphs = new List<string> { Places(facts, style, say) };

        if (facts.BusiestWeekday is not null || facts.LongestShiftHours > 0)
            paragraphs.Add((Busiest(facts, say) + Longest(facts, say)).Trim());

        if (facts.NightHours > 0)
            paragraphs.Add(say.Of($"Ночных часов {Hours(facts.NightHours, say)}.", $"Нічних годин {Hours(facts.NightHours, say)}."));

        paragraphs.Add(say.Of(
            "Пересчёт в одну валюту — на странице статистики, там же виден курс.",
            "Перерахунок у одну валюту — на сторінці статистики, там же видно курс."));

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
    private static string Places(AssistantFacts facts, MoneyStyle style, Say say) =>
        facts.Places.Length == 0
            ? say.Of("Ни одна смена не привязана к месту работы.", "Жодна зміна не прив'язана до місця роботи.")
            : say.Of("По местам: ", "За місцями: ")
              + string.Join(", ", facts.Places
                  .OrderByDescending(place => place.Earned)
                  .Select(place => $"{place.Name} — {Amount(place, style)} за {Hours(place.Hours, say)}"))
              + ".";

    /// <summary>How this period sits against the one before it, when both exist.</summary>
    private static string? Change(AssistantFacts facts, Purse purse, Say say)
    {
        if (facts.PreviousEarned <= 0 || facts.Earned <= 0) return null;

        var delta = (double)((facts.Earned - facts.PreviousEarned) / facts.PreviousEarned) * 100;

        if (Math.Abs(delta) < 3)
            return say.Of(
                "Это почти столько же, сколько в прошлый такой же период.",
                "Це майже стільки ж, скільки в попередній такий самий період.");

        return delta > 0
            ? say.Of(
                $"Это на {Math.Round(delta)}% больше, чем в прошлый такой же период ({purse.Of(facts.PreviousEarned)}).",
                $"Це на {Math.Round(delta)}% більше, ніж у попередній такий самий період ({purse.Of(facts.PreviousEarned)}).")
            : say.Of(
                $"Это на {Math.Round(-delta)}% меньше, чем в прошлый такой же период ({purse.Of(facts.PreviousEarned)}).",
                $"Це на {Math.Round(-delta)}% менше, ніж у попередній такий самий період ({purse.Of(facts.PreviousEarned)}).");
    }

    private static string Share(decimal part, decimal whole, Say say) =>
        whole <= 0 ? say.Of("неизвестную долю", "невідому частку") : $"{Math.Round(part / whole * 100)}%";

    /// <summary>"26 августа", "26 серпня" — a day as people say it.</summary>
    public static string Said(DateOnly date, Say say)
    {
        string[] ru =
        [
            "января", "февраля", "марта", "апреля", "мая", "июня",
            "июля", "августа", "сентября", "октября", "ноября", "декабря",
        ];
        string[] uk =
        [
            "січня", "лютого", "березня", "квітня", "травня", "червня",
            "липня", "серпня", "вересня", "жовтня", "листопада", "грудня",
        ];

        return $"{date.Day} {(say.IsUk ? uk : ru)[date.Month - 1]}";
    }

    private static string Said(string date, Say say) =>
        DateOnly.TryParse(date, out var parsed) ? Said(parsed, say) : date;
}
