using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Brief;

/// <summary>The brief in words, written without a model.</summary>
public static class BriefWriter
{
    public static (string Headline, string Body, string Tip, string Mood) Compose(
        BriefFacts facts,
        string? lang = null,
        MoneyStyle? style = null)
    {
        var say = Say.In(lang);

        style ??= MoneyStyle.Default.In(say.Lang);

        // The month in the one currency it was paid in, in the person's own
        // style. Paid in two, it has no one sum: the month is said a sum per
        // currency, and the goal, the forecast and the best day, each of
        // which would add złoty to hryvnia, are left unsaid.
        var months = facts.MonthByCurrency ?? [];
        var purse = Purse.For(style, months.Select(amount => amount.Currency));
        var money = (decimal value) => (purse ?? new Purse(style)).Of(value);
        var earned = purse is null ? Figures.Sums(months, style) : money(facts.MonthEarned);

        var headline = facts.ShiftName is null
            ? say.Of("Сегодня выходной", "Сьогодні вихідний")
            : $"{say.Of("Сегодня", "Сьогодні")} {facts.ShiftName} · {facts.ShiftFrom}–{facts.ShiftTo}";

        // Three zeros is not a summary of a month, it is a summary of an empty
        // app — and it was the first sentence anybody read after signing up.
        var body = new List<string>
        {
            facts.MonthShifts == 0
                ? say.Of(
                    "В этом месяце пока ни одной отмеченной смены.",
                    "Цього місяця поки жодної позначеної зміни.")
                : say.Of(
                    $"В этом месяце {facts.MonthShifts} {Telegram.TelegramCommands.Plural(facts.MonthShifts, "смена", "смены", "смен")}, {Math.Round(facts.MonthHours)} ч и {earned}.",
                    $"Цього місяця {facts.MonthShifts} {Telegram.TelegramCommands.Plural(facts.MonthShifts, "зміна", "зміни", "змін")}, {Math.Round(facts.MonthHours)} год і {earned}."),
        };

        if (purse is not null && facts.GoalProgress is double progress && facts.Goal is decimal goal)
        {
            var left = Math.Max(0, goal - facts.MonthEarned);

            // A month that closed in the red makes the share of the goal a
            // small negative, and rounding it lands on negative zero: the
            // day's summary read «осталось 40 156 ₴ (-0%)». Nothing has been
            // put towards a goal here, and that is nought per cent.
            var share = Math.Max(0, Math.Round(progress * 100));

            body.Add(progress >= 1
                ? say.Of(
                    $"Цель {money(goal)} уже взята — дальше всё сверху.",
                    $"Ціль {money(goal)} уже взята — далі все зверху.")
                : say.Of(
                    $"До цели {money(goal)} осталось {money(left)} ({share}%).",
                    $"До цілі {money(goal)} лишилося {money(left)} ({share}%)."));
        }
        // The forecast counts the shifts still planned, which can be at a
        // place paid in another currency than the month so far.
        else if (purse is not null
                 && Purse.For(style, months.Select(amount => amount.Currency).Concat(facts.PlannedCurrencies ?? [])) is { } ahead
                 && facts.ProjectedMonth > facts.MonthEarned)
        {
            body.Add(say.Of(
                $"К концу месяца выйдет около {ahead.Of(facts.ProjectedMonth)}, считая уже поставленные смены.",
                $"До кінця місяця вийде близько {ahead.Of(facts.ProjectedMonth)}, враховуючи вже поставлені зміни."));
        }

        if (facts.StreakDays >= 3)
        {
            body.Add(say.Of(
                $"Серия: {facts.StreakDays} {Telegram.TelegramCommands.Plural(facts.StreakDays, "день", "дня", "дней")} подряд со сменами.",
                $"Серія: {facts.StreakDays} {Telegram.TelegramCommands.Plural(facts.StreakDays, "день", "дні", "днів")} поспіль зі змінами."));
        }

        if (facts.DaysToPayday is int days && facts.PaydayAmounts is { } due && due.Any(amount => amount.Amount > 0))
        {
            var amount = Figures.Sums(due, style);

            body.Add(days == 0
                ? say.Of(
                    $"Сегодня день выплаты — ждём около {amount}.",
                    $"Сьогодні день виплати — чекаємо близько {amount}.")
                : say.Of(
                    $"Ближайшие деньги через {days} дн.: около {amount}.",
                    $"Найближчі гроші через {days} дн.: близько {amount}."));
        }

        var tip = Tip(facts, money, say, purse is not null);
        var mood = facts.ShiftName is null ? "🌤️" : facts.StreakDays >= 4 ? "🔥" : "💪";

        return (headline, string.Join(' ', body), tip, mood);
    }

    private static string Tip(BriefFacts facts, Func<decimal, string> money, Say say, bool oneCurrency)
    {
        // Nothing recorded anywhere is a different situation from a quiet day,
        // and the advice for it is the only advice that applies: there is
        // nothing to check, so say where to start instead.
        if (facts.MonthShifts == 0 && facts.BestDayAmount == 0 && facts.MonthEarned == 0)
            return say.Of(
                "Отметьте свои смены на календаре — дальше приложение посчитает само.",
                "Позначте свої зміни в календарі — далі застосунок порахує сам.");

        // Today first: advice about the day in hand beats a fact about the
        // month, however interesting the fact is.
        if (facts.Highlights.Length > 0) return facts.Highlights[0];

        if (facts.ShiftName is null)
            return say.Of(
                "Выходной — хороший день, чтобы проверить, все ли смены недели отмечены.",
                "Вихідний — добрий день, щоб перевірити, чи всі зміни тижня позначені.");

        if (oneCurrency && facts.TipsShare >= 0.2m)
            return say.Of(
                $"Чаевые дают {Math.Round(facts.TipsShare * 100)}% дохода — вносите их в тот же вечер, пока помните.",
                $"Чайові дають {Math.Round(facts.TipsShare * 100)}% доходу — вносьте їх того самого вечора, поки пам’ятаєте.");

        if (oneCurrency && facts.BestDayAmount > 0 && facts.BestDayDate is not null)
            return say.Of(
                $"Лучший день месяца — {facts.BestDayDate}: {money(facts.BestDayAmount)}. Посмотрите, что тогда совпало.",
                $"Найкращий день місяця — {facts.BestDayDate}: {money(facts.BestDayAmount)}. Подивіться, що тоді збіглося.");

        return say.Of(
            "Отметьте чаевые сразу после смены: через день цифра всегда врёт.",
            "Позначайте чайові одразу після зміни: за день цифра завжди бреше.");
    }
}
