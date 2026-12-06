using Microsoft.EntityFrameworkCore;

using Shifter.Application.Features.Account;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Brief;

/// <summary>Today's brief, and whether the outside model words this account's briefs: then our own words stand only until its words are in.</summary>
public sealed record TodaysBrief(DailyBrief Brief, bool ModelWording);

/// <summary>The day page's blocks and the facts under them.</summary>
public sealed record BriefPage(BriefBlockDto[] Blocks, BriefFacts Facts);

/// <summary>The daily brief: our numbers, said in words.</summary>
public sealed class BriefService
{
    /// <summary>How a brief the outside model worded is marked, as against "local".</summary>
    public const string ModelSource = "model";

    /// <summary>How many days back a written brief is kept.</summary>
    public const int BriefRetentionDays = 7;

    private readonly ShifterDbContext _db;
    private readonly IDayHandler _days;
    private readonly GeminiBriefClient _model;
    private readonly IReconciliationHandler _reconciliation;
    private readonly BriefWordingQueue _wordings;

    public BriefService(
        ShifterDbContext db,
        IDayHandler days,
        GeminiBriefClient model,
        IReconciliationHandler reconciliation,
        BriefWordingQueue wordings)
    {
        _db = db;
        _days = days;
        _model = model;
        _reconciliation = reconciliation;
        _wordings = wordings;
    }

    public async Task<TodaysBrief> ForTodayAsync(
        int userId,
        DateOnly today,
        CancellationToken ct,
        string? lang = null,
        MoneyStyle? style = null)
    {
        var language = Say.Known(lang);

        style ??= MoneyStyle.Default.In(language);

        var existing = await _db.DailyBriefs
            .AsNoTracking()
            .FirstOrDefaultAsync(
                brief => brief.UserId == userId && brief.Date == today && brief.Language == language,
                ct);

        var facts = await GatherAsync(userId, today, ct);

        // The month's money goes to the outside model only for an account that
        // asked for its wording. Everybody else gets the words this
        // application writes itself, and nothing leaves.
        var consented = await OutsideConsent.ModelWordingAsync(_db, userId, ct);
        var local = BriefWriter.Compose(facts, language, style);
        var wording = consented && _model.Enabled;

        // Same day, same money: the words still describe the situation, so
        // they stand. Once the month has moved they do not, and a paragraph
        // quoting yesterday's total beside a table showing today's reads as a
        // bug rather than as a cache. Words the model wrote stand only while
        // the consent they were written under does: taken back, they are not
        // shown again, today's included.
        if (existing is not null
            && existing.EarnedAtWriting == facts.MonthEarned
            // The forecast moves with a shift booked or a week of leave while
            // the earnings stand still; words quoting the old one beside a
            // chart and a tile showing the new one are stale too.
            && existing.ProjectedAtWriting == facts.ProjectedMonth
            && (consented || existing.Source != ModelSource))
        {
            // Our own words are handed back in the style this page asked in,
            // and not saved: the phone asks in the default style and the page
            // in the person's own, and neither should push the other's words
            // out of the table, or send the day to the model again.
            if (existing.Source != ModelSource)
            {
                existing.Body = local.Body;
                existing.Tip = NoTip(local.Tip);
            }

            return new TodaysBrief(existing, wording);
        }

        if (existing is not null)
        {
            await _db.DailyBriefs
                .Where(brief => brief.Id == existing.Id)
                .ExecuteDeleteAsync(ct);
        }

        // A day keeps one brief whatever its language: the table allows one
        // row per person per day. The brief kept in the other language makes
        // way for this one. Left standing, it won the insert below and was
        // handed back in its own language, on every request in this one,
        // each a fresh call to the model whose words were then thrown away.
        // Switching back costs one more writing, which is what a language
        // switch is worth; a day asked for in one language is written once.
        await _db.DailyBriefs
            .Where(brief => brief.UserId == userId && brief.Date == today && brief.Language != language)
            .ExecuteDeleteAsync(ct);

        // Without the consent the model's words go too, in whatever language
        // they are: a race could otherwise put them in front of this reader.
        if (!consented)
        {
            await _db.DailyBriefs
                .Where(brief => brief.UserId == userId && brief.Date == today && brief.Source == ModelSource)
                .ExecuteDeleteAsync(ct);
        }

        // A brief is about one day and is read on that day and the next.
        // Kept, it only grows the table, so a person's old ones go whenever
        // a new one is written: the table holds about a week per person.
        var expired = today.AddDays(-BriefRetentionDays);

        await _db.DailyBriefs
            .Where(brief => brief.UserId == userId && brief.Date < expired)
            .ExecuteDeleteAsync(ct);

        // Our own words go out now and are kept, whoever may word them later.
        // The model is not waited for: it answers in a second or two on a good
        // day and in twenty on a bad one, and the calendar under this brief
        // used to wait with it. It words the brief behind the answer, and the
        // next visit reads its words from the table.
        var brief = new DailyBrief
        {
            UserId = userId,
            Date = today,
            Headline = local.Headline,
            Body = local.Body,
            Tip = NoTip(local.Tip),
            Mood = local.Mood,
            Source = "local",
            Language = language,
            EarnedAtWriting = facts.MonthEarned,
            ProjectedAtWriting = facts.ProjectedMonth,
        };

        _db.DailyBriefs.Add(brief);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two tabs opened the dashboard at once; the first one wins.
            _db.Entry(brief).State = EntityState.Detached;

            var winner = await _db.DailyBriefs
                .AsNoTracking()
                .FirstOrDefaultAsync(row => row.UserId == userId && row.Date == today, ct);

            // Unless the winner is in the other language — the phone and the
            // page asked at the same moment in different ones — or it is the
            // model's and the consent has just been taken back: then ours is
            // shown, and not kept.
            return new TodaysBrief(
                winner is not null
                && winner.Language == language
                && (consented || winner.Source != ModelSource)
                    ? winner
                    : brief,
                wording);
        }

        if (wording) _wordings.Enqueue(new BriefWording(userId, today, language, facts));

        return new TodaysBrief(brief, wording);
    }

    /// <summary>
    /// Has the model word a brief already written in our own words, and puts its words in their place. Nothing is
    /// asked, and nothing written, unless the brief kept for that day is still ours, in that language and about the
    /// same money, and its owner still agrees: a month that moved, a language switched or a consent taken back while
    /// the brief waited has made the question a different one.
    /// </summary>
    public async Task WordAsync(BriefWording wording, CancellationToken ct)
    {
        var (userId, day, language, facts) = wording;

        IQueryable<DailyBrief> Standing() => _db.DailyBriefs.Where(brief =>
            brief.UserId == userId
            && brief.Date == day
            && brief.Language == language
            && brief.Source != ModelSource
            && brief.EarnedAtWriting == facts.MonthEarned
            && brief.ProjectedAtWriting == facts.ProjectedMonth
            && _db.Users.Any(user => user.Id == userId && user.ModelWording));

        // Asked first so a call that is paid for is not made for words that
        // could not be kept.
        if (!await Standing().AnyAsync(ct)) return;

        var written = await _model.WriteAsync(userId, facts, ct, language);

        if (written is not { } worded) return;

        // The headline stays ours: it names today's shift, and the model is
        // never told what a shift is called. Written under the same
        // conditions it was asked under, in one statement, so whatever
        // changed while the model was thinking keeps its own brief.
        await Standing().ExecuteUpdateAsync(set => set
            .SetProperty(brief => brief.Body, worded.Body)
            .SetProperty(brief => brief.Tip, NoTip(worded.Tip))
            .SetProperty(brief => brief.Mood, worded.Mood)
            .SetProperty(brief => brief.Source, ModelSource), ct);
    }

    private static string? NoTip(string? tip) => string.IsNullOrWhiteSpace(tip) ? null : tip;

    /// <summary>The brief for a day as our own writer puts it: no model asked, nothing kept.</summary>
    public async Task<DailyBrief> InOurWordsAsync(
        int userId,
        DateOnly day,
        CancellationToken ct,
        string? lang = null,
        MoneyStyle? style = null)
    {
        var language = Say.Known(lang);
        var facts = await GatherAsync(userId, day, ct);
        var (headline, body, tip, mood) = BriefWriter.Compose(facts, language, style ?? MoneyStyle.Default.In(language));

        return new DailyBrief
        {
            UserId = userId,
            Date = day,
            Headline = headline,
            Body = body,
            Tip = string.IsNullOrWhiteSpace(tip) ? null : tip,
            Mood = mood,
            Source = "local",
            Language = language,
            EarnedAtWriting = facts.MonthEarned,
            ProjectedAtWriting = facts.ProjectedMonth,
        };
    }

    /// <summary>The day page: the same brief, plus everything the figures noticed, arranged in blocks.</summary>
    public async Task<BriefBlockDto[]> BlocksAsync(
        int userId,
        DateOnly today,
        CancellationToken ct,
        string? lang = null,
        MoneyStyle? style = null)
        => (await PageAsync(userId, today, ct, lang, style)).Blocks;

    /// <summary>The blocks and the facts they were built from, which the chart beside them draws: one reading of the month for both.</summary>
    public async Task<BriefPage> PageAsync(
        int userId,
        DateOnly today,
        CancellationToken ct,
        string? lang = null,
        MoneyStyle? style = null)
    {
        // The month, last month's days and its same stretch, and the days
        // ahead, from one read of the days rather than a calendar's worth of
        // reads for each: the blocks need the next shift's name and last
        // month's worked dates, not their totals.
        var around = await _days.BriefDaysAsync(userId, today, ct);
        var month = around.Month;

        var facts = await GatherAsync(userId, today, month, around.Places, ct);

        var next = around.Ahead
            .Where(day => day.shifts.Length > 0)
            .OrderBy(day => day.date)
            .FirstOrDefault();
        var nextShift = next?.shifts.FirstOrDefault();

        // The payday now rides in the facts, computed once from the same
        // reconciliation the payouts page reads — asking again here was the
        // second opinion this file warned about.
        var ahead = new AheadFacts(
            next?.date,
            nextShift?.name,
            nextShift?.start_time,
            facts.DaysToPayday,
            facts.PaydayAmounts);

        // The rest somebody counts as enough is theirs, so it is read from
        // their account rather than assumed. Eleven is the EU daily rule and
        // what an account holds until anybody says otherwise.
        var restHours = await _db.Users
            .Where(user => user.Id == userId)
            .Select(user => (double?)user.RestHours)
            .FirstOrDefaultAsync(ct) ?? RestBetweenShifts.DefaultHours;

        // The run of closed weekly goals: read here because the blocks are
        // pure and the shelf lives in the database.
        var weekCheers = await _db.GoalCheers.AsNoTracking()
            .Where(cheer => cheer.UserId == userId && cheer.Period == GoalPeriod.Week)
            .Select(cheer => cheer.PeriodFrom)
            .ToArrayAsync(ct);

        var goalStreak = GoalStreaks.Weekly(weekCheers, today);

        var blocks = BriefBlocks.Build(
            month,
            around.Previous,
            around.SameStretch,
            today,
            facts,
            ahead,
            lang,
            restHours,
            goalStreak,
            style ?? MoneyStyle.Default.In(lang));

        return new BriefPage(blocks, facts);
    }

    /// <summary>Only finished numbers, straight from the handlers the screens read.</summary>
    public async Task<BriefFacts> GatherAsync(int userId, DateOnly today, CancellationToken ct)
    {
        var monthFrom = new DateOnly(today.Year, today.Month, 1);
        var monthTo = monthFrom.AddMonths(1).AddDays(-1);

        return await GatherAsync(userId, today, await _days.ListAsync(userId, monthFrom, monthTo, ct), null, ct);
    }

    /// <summary>The facts, from the month already read.</summary>
    /// <param name="places">Every place, archived ones included, where they have been read already.</param>
    private async Task<BriefFacts> GatherAsync(
        int userId, DateOnly today, DaysDto month, Location[]? places, CancellationToken ct)
    {
        var monthFrom = new DateOnly(today.Year, today.Month, 1);
        var monthTo = monthFrom.AddMonths(1).AddDays(-1);

        var todayDay = month.days.FirstOrDefault(day => day.date == today);
        var shift = todayDay?.shifts.FirstOrDefault();

        // The month's end by the rule the dashboard tile and the statistics
        // use: earned so far, the shifts booked ahead, the pace on the days
        // still empty. A straight line through the total stood beside the
        // tile on one screen with a sum half as large again.
        var projected = MonthForecast.Of(month, monthFrom, monthTo, today).Rounded;

        // The month's goal by the rule the dashboard tile, the statistics page
        // and the goal reached push read: a goal pinned to this month, else the
        // standing one. The latest pin of any month stood in for it before, so
        // a goal set for next month already showed in this one's summary.
        var goals = await _db.Goals.AsNoTracking().Where(row => row.UserId == userId).ToArrayAsync(ct);
        var goal = GoalCalculator.ActiveOver(goals, monthFrom, monthTo)?.Target;

        var best = month.days.OrderByDescending(day => day.earned).FirstOrDefault();

        // The streak: consecutive days with work, counting back from today.
        var worked = month.days.Where(day => day.hours > 0).Select(day => day.date).ToHashSet();
        var streak = 0;

        for (var cursor = today; worked.Contains(cursor); cursor = cursor.AddDays(-1)) streak++;

        // When money actually lands, from the same reconciliation the
        // payouts page reads — one answer to one question. The brief's own
        // sentence, the blocks and the chart's amber tick all used to have
        // opinions: this figure said "period closes tomorrow" while the
        // blocks said "money in six days", and both were on screen at once.
        var schedule = await _reconciliation.BuildAsync(
            userId, today.AddDays(-45), today.AddDays(60), ct);

        var due = Shifter.Application.Features.business.DTOs.NextPayout.From(schedule, today);

        // With nothing owed yet, the period's own close is still an honest
        // "when it will be counted" — the fallback, never the headline.
        DateOnly? payday = due?.due_on;

        if (payday is null)
        {
            var open = places is null
                ? await _db.Locations
                    .AsNoTracking()
                    .Where(place => place.UserId == userId && !place.Archived)
                    .ToArrayAsync(ct)
                : places.Where(place => !place.Archived).ToArray();

            payday = open
                .Select(place => PayPeriodCalculator.PeriodFor(place, today).To)
                .Where(date => date >= today)
                .OrderBy(date => date)
                .Select(date => (DateOnly?)date)
                .FirstOrDefault();
        }

        // The places of the shifts still planned this month: the forecast and
        // the plan count them, and they may pay in another currency.
        var plannedShifts = month.days
            .SelectMany(day => day.shifts)
            .Where(entry => !entry.worked)
            .Select(entry => entry.shift_id)
            .Distinct()
            .ToArray();

        var plannedCurrencies = plannedShifts.Length == 0
            ? []
            : await _db.Shifts
                .AsNoTracking()
                .Where(template => plannedShifts.Contains(template.Id))
                .Select(template => template.Location == null ? "" : template.Location.Currency)
                .Distinct()
                .ToArrayAsync(ct);

        return new BriefFacts(
            today.ToString("yyyy-MM-dd"),
            today.DayOfWeek.ToString(),
            shift?.name,
            shift?.start_time,
            shift?.end_time,
            // To the kopeck, as the page's own «Доход» writes the month: the
            // brief rounding it to whole hryvnia put «3 226 ₴» on the screen
            // beside «₴3 226,25».
            Kopecks.Round(month.total_earned),
            month.days_worked,
            Math.Round(month.hours, 1),
            goal,
            goal is decimal target && target > 0 ? (double)(month.total_earned / target) : null,
            projected,
            streak,
            Kopecks.Round(best?.earned ?? 0m),
            best is null || best.earned <= 0 ? null : best.date.ToString("dd.MM"),
            month.total_earned > 0 ? Math.Round(month.tips_earned / month.total_earned, 3) : 0m,
            payday is DateOnly next ? next.DayNumber - today.DayNumber : null,
            due?.amounts,
            [],
            month.by_location
                .GroupBy(place => Shifter.Domain.Payroll.Currencies.Code(place.currency))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new CurrencyAmount(group.Key, group.Sum(place => place.earned)))
                .ToArray(),
            plannedCurrencies);
    }
}
