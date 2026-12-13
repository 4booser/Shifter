using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Text;
using Shifter.Application.Features.Account;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Assistant;

/// <summary>The assistant.</summary>
public sealed class AssistantService
{
    /// <summary>Long enough to hold a conversation, short enough to load at once.</summary>
    private const int ThreadLength = 60;

    /// <summary>A question people can type but nobody should be able to post.</summary>
    private const int QuestionMax = 500;

    private readonly ShifterDbContext _db;
    private readonly IDayHandler _days;
    private readonly Shifter.Application.Features.Business.Services.Interfaces.IReconciliationHandler _reconciliation;
    private readonly GeminiAssistantClient _model;

    public AssistantService(
        ShifterDbContext db,
        IDayHandler days,
        Shifter.Application.Features.Business.Services.Interfaces.IReconciliationHandler reconciliation,
        GeminiAssistantClient model)
    {
        _db = db;
        _days = days;
        _reconciliation = reconciliation;
        _model = model;
    }

    public async Task<AssistantMessage[]> ThreadAsync(int userId, CancellationToken ct)
    {
        var rows = await _db.AssistantMessages
            .AsNoTracking()
            .Where(message => message.UserId == userId)
            .OrderByDescending(message => message.CreatedAt)
            .ThenByDescending(message => message.Id)
            .Take(ThreadLength)
            .ToArrayAsync(ct);

        // Read newest-first for the query, shown oldest-first like a chat.
        return rows.Reverse().ToArray();
    }

    public async Task<AssistantMessage> AskAsync(
        int userId,
        string question,
        DateOnly from,
        DateOnly to,
        DateOnly today,
        CancellationToken ct,
        MoneyStyle? style = null,
        string? lang = null)
    {
        var trimmed = (question ?? "").Trim();

        var say = Say.In(lang);

        if (trimmed.Length == 0) throw new ValidationException(say.Of("Спросите что-нибудь.", "Запитайте що-небудь."), ErrorCodes.AssistantEmpty);
        if (trimmed.Length > QuestionMax) throw new ValidationException(say.Of("Вопрос слишком длинный.", "Запитання задовге."), ErrorCodes.AssistantLong);

        _db.AssistantMessages.Add(new AssistantMessage
        {
            UserId = userId,
            Role = "user",
            Text = trimmed,
        });

        // The question can name its own period; the client's range is only
        // what to fall back on when it does not.
        var (asked, until) = AssistantPeriod.Of(trimmed, today, from, to);
        var facts = await FactsAsync(userId, asked, until, ct, today, lang);
        var local = AssistantWriter.Answer(trimmed, facts, style, lang);

        // The question and the period's money go to the outside model only for
        // an account that asked for its wording; otherwise the answer is the
        // one counted and worded here, and nothing leaves.
        var dressed = await OutsideConsent.ModelWordingAsync(_db, userId, ct)
            ? Checked(await _model.AnswerAsync(userId, trimmed, facts, ct, lang), facts, local)
            : null;

        var answer = new AssistantMessage
        {
            UserId = userId,
            Role = "assistant",
            Text = dressed ?? local,
            Source = dressed is null ? "local" : "model",
            // A hair later, so a thread ordered by time never shows the answer
            // above the question that caused it.
            CreatedAt = DateTime.UtcNow.AddMilliseconds(1),
        };

        _db.AssistantMessages.Add(answer);
        await _db.SaveChangesAsync(ct);

        return answer;
    }

    public async Task ClearAsync(int userId, CancellationToken ct)
        => await _db.AssistantMessages.Where(message => message.UserId == userId).ExecuteDeleteAsync(ct);

    /// <summary>The written-out period: our figures, and prose around them.</summary>
    public async Task<AssistantReportDto> ReportAsync(
        int userId, DateOnly from, DateOnly to, CancellationToken ct, MoneyStyle? style = null, string? lang = null)
    {
        style ??= MoneyStyle.Default.In(lang);

        if (to < from) (from, to) = (to, from);

        if (to.DayNumber - from.DayNumber > 400)
            throw new ValidationException(Say.In(lang).Of(
                "Больше года за раз мы не разбираем.", "Більше року за раз ми не розбираємо."), ErrorCodes.AssistantRange);

        var facts = await FactsAsync(userId, from, to, ct, lang: lang);
        var (summary, paragraphs) = AssistantWriter.Report(facts, style, lang);

        // Under the same consent as an answer: without it the period is
        // written out here.
        var dressed = await OutsideConsent.ModelWordingAsync(_db, userId, ct)
            ? Checked(await _model.ReportAsync(userId, facts, ct, lang), facts, summary, string.Join("\n", paragraphs))
            : null;

        var prose = dressed is null
            ? paragraphs
            : dressed.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new AssistantReportDto(
            facts.Period,
            $"{from:yyyy-MM-dd}",
            $"{to:yyyy-MM-dd}",
            summary,
            prose,
            Stats(facts, AssistantWriter.PurseOf(facts, style), Say.In(lang)),
            dressed is null ? "local" : "model");
    }

    /// <summary>Letters as letters: escaped, a place's name would add the digits of \u0411 to the numbers allowed.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions AsWritten = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The model's words, or null where a number in them is not one it was given: not in the facts, not in our own
    /// text of the same facts. The reader then gets our own text, marked as ours.
    /// </summary>
    /// <remarks>
    /// The question is not a source. «Did I make 90 000?» answered «yes, 90 000» would pass on the strength of the
    /// person's own guess, and read as the app agreeing with it.
    /// </remarks>
    private static string? Checked(string? dressed, AssistantFacts facts, params string[] ours)
    {
        if (dressed is null) return null;

        if (ModelNumbers.Agree(dressed, [System.Text.Json.JsonSerializer.Serialize(facts, AsWritten), .. ours])) return dressed;

        Serilog.Log.Warning("The model wrote a number the facts do not hold; our own words went out instead");

        return null;
    }

    /// <summary>The tiles over the report. A period paid in two currencies has no one sum to put on a tile, so it keeps the counts.</summary>
    private static AssistantStatDto[] Stats(AssistantFacts facts, Purse? purse, Say say)
    {
        var stats = new List<AssistantStatDto>();

        if (purse is not null) stats.Add(new AssistantStatDto(say.Of("Заработано", "Зароблено"), purse.Of(facts.Earned), null));

        stats.Add(new AssistantStatDto(say.Of("Смен", "Змін"), AssistantWriter.Count(facts.Shifts), null));
        stats.Add(new AssistantStatDto(say.Of("Часов", "Годин"), AssistantWriter.Count(facts.Hours), null));

        if (purse is null) return stats.ToArray();

        stats.Add(new AssistantStatDto(say.Of("В час", "За годину"), purse.Of(facts.PerHour), null));

        if (facts.TipsEarned > 0) stats.Add(new AssistantStatDto(say.Of("Чаевые", "Чайові"), purse.Of(facts.TipsEarned), null));
        if (facts.RevenueEarned > 0) stats.Add(new AssistantStatDto(say.Of("Процент", "Відсоток"), purse.Of(facts.RevenueEarned), null));
        if (facts.Tax > 0) stats.Add(new AssistantStatDto(say.Of("На руки", "На руки"), purse.Of(facts.Net), null));

        return stats.ToArray();
    }

    /// <summary>What the assistant would like to ask, newest blanks first.</summary>
    public async Task<AssistantGaps.Gap[]> GapsAsync(
        int userId, DateOnly today, CancellationToken ct, string? lang = null)
    {
        // Six weeks back: far enough to catch a forgotten fortnight, near
        // enough that somebody still remembers the answer.
        var range = await _days.ListAsync(userId, today.AddDays(-42), today, ct);

        return AssistantGaps.Find(range.days, today, lang);
    }

    /// <summary>Writes one answer back where it belongs.</summary>
    public async Task AnswerGapAsync(
        int userId, string kind, DateOnly date, int? shiftId, decimal value, CancellationToken ct)
    {
        if (value < 0m) throw new ValidationException("Сумма не может быть отрицательной.", ErrorCodes.MoneyNegative);

        var range = await _days.ListAsync(userId, date, date, ct);
        var day = range.days.FirstOrDefault(entry => entry.date == date)
            ?? throw new NotFoundException("Такого дня нет.", ErrorCodes.DayMissing);

        var shifts = day.shifts.Select(shift => new DayShiftSaveDto(
            shift.shift_id,
            shift.worked,
            shift.needs_cover,
            shift.actual_start,
            shift.actual_end,
            shift.break_minutes,
            kind == "revenue" && shift.shift_id == shiftId ? value : shift.revenue,
            auto_closed: shift.auto_closed)).ToArray();

        var save = new DaySaveDto(
            shifts,
            day.sales.Select(sale => new DaySaleSaveDto(sale.sales_id, sale.quantity)).ToArray(),
            kind == "tips" ? value : day.tips,
            day.tips_cash,
            day.deductions,
            day.deduction_reason,
            day.note,
            day.colour,
            kind == "pool" ? value : day.tip_pool);

        await _days.SaveAsync(save, userId, date, ct);
    }

    private async Task<AssistantFacts> FactsAsync(
        int userId, DateOnly from, DateOnly to, CancellationToken ct, DateOnly? today = null, string? lang = null)
    {
        var say = Say.In(lang);
        var range = await _days.ListAsync(userId, from, to, ct);

        // The same span again, immediately before: "more than last time" is
        // the comparison people make, and it needs equal lengths to be fair.
        var span = to.DayNumber - from.DayNumber + 1;
        var previous = await _days.ListAsync(userId, from.AddDays(-span), from.AddDays(-1), ct);

        // Money's next landing goes through the same rule as the payouts
        // page and the brief: two callers, one opinion (wave 64's law).
        var anchorDay = today ?? to;
        var schedule = await _reconciliation.BuildAsync(
            userId, anchorDay.AddDays(-45), anchorDay.AddDays(60), ct);
        var due = Shifter.Application.Features.Business.DTOs.NextPayout.From(schedule, anchorDay);

        var worked = range.days.Where(day => day.shifts.Any(shift => shift.worked)).ToArray();
        var best = worked.OrderByDescending(day => day.earned).FirstOrDefault();

        var byWeekday = worked
            .GroupBy(day => day.date.DayOfWeek)
            .OrderByDescending(group => group.Count())
            .FirstOrDefault();

        // Averaged over the worked days of each weekday, not summed: a
        // weekday worked twice as often would otherwise look twice as
        // generous. A day with no tips figure is a blank, not a zero.
        var tipDays = worked
            .Where(day => day.tips is not null)
            .GroupBy(day => day.date.DayOfWeek)
            .Select(group => new { group.Key, Average = group.Average(day => day.tips!.Value) })
            .OrderByDescending(row => row.Average)
            .FirstOrDefault();

        var longest = range.days
            .SelectMany(day => day.shifts.Where(shift => shift.worked))
            .Select(shift => shift.hours)
            .DefaultIfEmpty(0)
            .Max();

        return new AssistantFacts(
            $"{from:yyyy-MM-dd}",
            $"{to:yyyy-MM-dd}",
            Name(from, to, say, today),
            range.total_earned,
            range.planned_earned,
            range.net_earned,
            range.tax,
            range.days_worked,
            range.hours,
            // An hourly rate divided out of minutes is not a rate; the same
            // one-hour floor the web pages hold to.
            range.hours < 1 ? 0m : Kopecks.Round(range.total_earned / (decimal)range.hours),
            range.shifts_earned,
            range.revenue_earned,
            range.revenue_counted,
            range.tips_earned,
            range.sales_earned,
            range.period_earned,
            range.overtime_earned,
            range.premium_earned,
            range.tip_out,
            range.deductions,
            range.overtime_hours,
            range.night_hours,
            best?.earned ?? 0m,
            best is null ? null : $"{best.date:yyyy-MM-dd}",
            byWeekday is null ? null : Weekday(byWeekday.Key, say),
            tipDays is null ? null : Weekday(tipDays.Key, say),
            tipDays?.Average ?? 0m,
            (decimal)longest,
            range.days.Count(day => day.shifts.Length == 0),
            range.by_location
                // Shifts with no place land in a synthetic bucket the totals
                // name in English; the assistant writes prose and must not
                // read "No location" out loud.
                .Select(place => new AssistantPlace(
                    place.location_id == 0 ? say.Of(PlaceAliases.NoPlace, PlaceAliases.NoPlaceUk) : place.name,
                    place.hours,
                    place.earned,
                    // An empty code means the place pays in whatever the app
                    // is set to: the writer reads it in the person's style.
                    place.currency.Length == 3 ? place.currency.ToUpperInvariant() : ""))
                .ToArray(),
            // Only a period paid in the same one currency is a yardstick: the
            // writer quotes it in this period's.
            RangeMoney.Comparable(range, previous) ? previous.total_earned : 0m,
            range.currencies,
            due is null ? null : due.due_on.DayNumber - anchorDay.DayNumber,
            due?.amounts);
    }

    /// <summary>What to call this span in a sentence, after «за».</summary>
    private static string Name(DateOnly from, DateOnly to, Say say, DateOnly? today = null)
    {
        var days = to.DayNumber - from.DayNumber + 1;

        // One day is named the way somebody would say it out loud, which for
        // the two nearest days is not a date at all.
        if (days == 1 && today is DateOnly now)
        {
            if (from == now) return say.Of("сегодняшний день", "сьогоднішній день");
            if (from == now.AddDays(-1)) return say.Of("вчерашний день", "вчорашній день");

            return AssistantWriter.Said(from, say);
        }

        if (from.Day == 1 && to == new DateOnly(from.Year, from.Month, DateTime.DaysInMonth(from.Year, from.Month)))
            return $"{Month(from.Month, say)} {from.Year}";

        if (from.Month == 1 && from.Day == 1 && to.Month == 12 && to.Day == 31 && from.Year == to.Year)
            return say.Of($"{from.Year} год", $"{from.Year} рік");

        if (days == 7) return say.Of("неделю", "тиждень");
        if (days == 1) return AssistantWriter.Said(from, say);

        return say.Of($"{days} дн. с {from:dd.MM} по {to:dd.MM}", $"{days} дн. з {from:dd.MM} по {to:dd.MM}");
    }

    private static string Month(int month, Say say)
    {
        string[] ru =
        [
            "январь", "февраль", "март", "апрель", "май", "июнь",
            "июль", "август", "сентябрь", "октябрь", "ноябрь", "декабрь",
        ];
        string[] uk =
        [
            "січень", "лютий", "березень", "квітень", "травень", "червень",
            "липень", "серпень", "вересень", "жовтень", "листопад", "грудень",
        ];

        return (say.IsUk ? uk : ru)[month - 1];
    }

    /// <summary>A weekday as it follows «в» / «у»: «в среду», «у середу».</summary>
    private static string Weekday(DayOfWeek day, Say say) => day switch
    {
        DayOfWeek.Monday => say.Of("понедельник", "понеділок"),
        DayOfWeek.Tuesday => say.Of("вторник", "вівторок"),
        DayOfWeek.Wednesday => say.Of("среду", "середу"),
        DayOfWeek.Thursday => say.Of("четверг", "четвер"),
        DayOfWeek.Friday => say.Of("пятницу", "п'ятницю"),
        DayOfWeek.Saturday => say.Of("субботу", "суботу"),
        _ => say.Of("воскресенье", "неділю"),
    };
}

public record AssistantReportDto(
    string title,
    string from,
    string to,
    string summary,
    string[] paragraphs,
    AssistantStatDto[] stats,
    /// <summary>"model" or "local" — never hidden from the reader.</summary>
    string source);

public record AssistantStatDto(string label, string value, string? hint);
