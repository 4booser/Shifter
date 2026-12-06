using Shifter.Application.Common.Text;
using Shifter.Application.Features.business.DTOs;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Assistant;

/// <summary>The case for a raise, assembled out of somebody's own record.</summary>
public static class RaiseCase
{
    /// <summary>Below this there is nothing to say yet.</summary>
    private const int SettledInMonths = 3;

    public static RaiseCaseDto Build(
        Location place,
        LocationTotalDto here,
        LocationTotalDto[] everywhere,
        RaiseDto[] raises,
        int monthsHere,
        int coversTaken,
        DateOnly today,
        string? lang = null)
    {
        // The message below is sent to an employer as it is: in the language
        // the person reads the app in, never in another one.
        Say say = Say.In(lang);
        List<string> points = [];

        // 1. How long the rate has stood still. The single most persuasive
        //    fact, and the one nobody can produce from memory.
        RaiseDto? last = raises
            .Where(raise => raise.location_name == place.Name)
            .OrderByDescending(raise => raise.on)
            .FirstOrDefault();

        int monthsSince = last is null ? monthsHere : Months(last.on, today);

        if (monthsSince >= 6)
        {
            points.Add(last is null
                ? say.Of(
                    $"ставка не менялась за все {MonthsSaid(say, monthsHere)} работы здесь",
                    $"ставка не змінювалася за всі {MonthsSaid(say, monthsHere)} роботи тут")
                : say.Of(
                    $"ставка не менялась {MonthsSaid(say, monthsSince)} — с {last.on:dd.MM.yyyy}",
                    $"ставка не змінювалася {MonthsSaid(say, monthsSince)} — з {last.on:dd.MM.yyyy}"));
        }

        // 2. What this place pays against the others they actually work. Not a
        //    market figure — their own, which is the only comparison they can
        //    defend without arguing about somebody else's data.
        LocationTotalDto[] others = everywhere
            .Where(entry => entry.location_id != here.location_id && entry.hours > 0)
            .ToArray();

        if (here.hours > 0 && others.Length > 0)
        {
            decimal best = others.Max(entry => entry.per_hour);

            if (best > here.per_hour && here.per_hour > 0m)
            {
                decimal gap = Math.Round((best - here.per_hour) * 100m / here.per_hour, 0);

                if (gap >= 10m)
                {
                    points.Add(say.Of(
                        $"час здесь на {gap}% ниже, чем в другом месте, где вы работаете",
                        $"година тут на {gap}% нижча, ніж в іншому місці, де ви працюєте"));
                }
            }
        }

        // 3. Shifts taken at short notice for somebody else. The favour nobody
        //    writes down, which is exactly why it is worth writing down.
        if (coversTaken > 0)
        {
            points.Add(say.Of(
                $"вы закрыли {Plural(say, coversTaken, ("смену", "смены", "смен"), ("зміну", "зміни", "змін"))} за других",
                $"ви закрили {Plural(say, coversTaken, ("смену", "смены", "смен"), ("зміну", "зміни", "змін"))} за інших"));
        }

        // 4. The plain weight of the record. Last, because it is the least
        //    pointed of the four and reads as filler if it leads.
        if (here.days_worked >= 30)
        {
            points.Add(say.Of(
                $"{Plural(say, here.days_worked, ("смена", "смены", "смен"), ("зміна", "зміни", "змін"))} и {Hours(say, here.hours)} здесь",
                $"{Plural(say, here.days_worked, ("смена", "смены", "смен"), ("зміна", "зміни", "змін"))} і {Hours(say, here.hours)} тут"));
        }

        bool worthAsking = monthsHere >= SettledInMonths && points.Count >= 2;

        return new RaiseCaseDto(
            place.Id,
            place.Name,
            monthsHere,
            monthsSince,
            Kopecks.Round(here.per_hour),
            [.. points],
            worthAsking,
            worthAsking ? Message(points, say) : null,
            Weakness(monthsHere, points.Count, say));
    }

    /// <summary>A short message somebody can send as it is, or read once and then say in their own words.</summary>
    private static string Message(List<string> points, Say say)
    {
        string reasons = string.Join(";\n— ", points);

        return say.Of(
                "Здравствуйте! Хотел(а) бы обсудить пересмотр ставки.\n\n",
                "Добрий день! Хотів(ла) б обговорити перегляд ставки.\n\n")
            + $"— {reasons}.\n\n"
            + say.Of(
                "Понимаю, что это разговор не на одну минуту — скажите, когда вам удобно.",
                "Розумію, що це розмова не на одну хвилину — скажіть, коли вам зручно.");
    }

    /// <summary>Why the case is thin, where it is.</summary>
    private static string? Weakness(int monthsHere, int points, Say say)
    {
        if (monthsHere < SettledInMonths)
        {
            // «меньше трёх месяцев»: after «меньше» the word takes the
            // genitive, which is not the form a bare count would pick.
            string months = Plural(say, SettledInMonths, ("месяца", "месяцев", "месяцев"), ("місяців", "місяців", "місяців"));

            return say.Of(
                $"Вы здесь меньше {months}. "
                + "Просить прибавку сейчас — почти наверняка услышать «давайте позже», и это будет справедливо.",
                $"Ви тут менше {months}. "
                + "Просити підвищення зараз — майже напевно почути «давайте пізніше», і це буде справедливо.");
        }

        if (points < 2)
        {
            return say.Of(
                "Пока нет двух вещей, которые можно предъявить. "
                + "Через несколько месяцев или после пары закрытых чужих смен разговор будет другим.",
                "Поки немає двох речей, які можна показати. "
                + "За кілька місяців або після кількох закритих чужих змін розмова буде іншою.");
        }

        return null;
    }

    private static int Months(DateOnly from, DateOnly to)
        => ((to.Year - from.Year) * 12) + to.Month - from.Month;

    /// <summary>Hours, declined and grouped — this line is copied into a message and read out to a manager.</summary>
    private static string Hours(Say say, double value)
        => Plural(say, (int)Math.Round(value), ("час", "часа", "часов"), ("година", "години", "годин"));

    private static string MonthsSaid(Say say, int count)
        => Plural(say, count, ("месяц", "месяца", "месяцев"), ("місяць", "місяці", "місяців"));

    /// <summary>Both languages decline after a number, and here it is read aloud.</summary>
    private static string Plural(
        Say say, int count, (string One, string Few, string Many) ru, (string One, string Few, string Many) uk)
        => $"{Figures.Count(count, say.IsUk ? Figures.Uk : Figures.Ru)} {say.Word(count, ru, uk)}";
}
