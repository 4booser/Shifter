using System.Security.Cryptography;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Common.Time;
using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Mail;

/// <summary>Sends the month's letter, once, to the people who asked for it.</summary>
public sealed class MonthlyLetterService : BackgroundService
{
    /// <summary>Checked hourly rather than by cron: a process that was down at midnight on the first should still send that…</summary>
    private static readonly TimeSpan Period = TimeSpan.FromHours(1);

    /// <summary>Not at midnight.</summary>
    private const int SendHour = 9;

    private readonly IServiceScopeFactory _scopes;

    public MonthlyLetterService(IServiceScopeFactory scopes) => _scopes = scopes;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Period);

        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await PassAsync(DateTime.UtcNow, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error(exception, "The monthly letter pass failed");
            }
        }
    }

    /// <summary>The month a letter sent now would be about, as "2026-08".</summary>
    public static string MonthFor(DateTime now) => now.AddMonths(-1).ToString("yyyy-MM");

    /// <summary>One pass, for the timer and for a test.</summary>
    public async Task PassAsync(DateTime now, CancellationToken ct)
    {
        // The first week rather than the first day: a letter is worth sending
        // late and is never worth sending twice, and the stamp guarantees the
        // second half of that.
        if (now.Day > 7 || now.Hour < SendHour) return;

        using var scope = _scopes.CreateScope();

        var mail = scope.ServiceProvider.GetRequiredService<MailSender>();

        if (!mail.Enabled) return;

        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        var query = scope.ServiceProvider.GetRequiredService<IShifterQuery>();
        var clock = scope.ServiceProvider.GetRequiredService<AppClock>();
        var month = MonthFor(now);

        var waiting = await db.Users
            .AsNoTracking()
            .Where(user => user.MonthlyLetter
                && user.Email != null
                && (user.MonthlyLetterSent == null || user.MonthlyLetterSent != month))
            .Take(200)
            .ToArrayAsync(ct);

        foreach (var user in waiting)
        {
            // Stamped before the send, not after. A provider that accepts the
            // letter and then times out on the response would otherwise get a
            // second one on the next pass, and a duplicate letter costs more
            // trust than a missing one. And stamped only where the month is
            // not stamped yet, in one statement: a second process making the
            // same pass, or one still finishing the last, read the same list,
            // and only the pass whose stamp lands writes the letter.
            var key = user.LetterKey ?? NewKey();

            int stamped = await db.Users
                .Where(row => row.Id == user.Id
                    && row.MonthlyLetter
                    && (row.MonthlyLetterSent == null || row.MonthlyLetterSent != month))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(row => row.MonthlyLetterSent, month)
                    .SetProperty(row => row.LetterKey, row => row.LetterKey ?? key), ct);

            if (stamped != 1) continue;

            user.MonthlyLetterSent = month;
            user.LetterKey ??= key;

            try
            {
                await SendAsync(query, clock, mail, user, month, ct);
            }
            catch (Exception exception)
            {
                Log.Warning(exception, "Could not write to {User} about {Month}", user.Id, month);
            }
        }
    }

    private static async Task SendAsync(
        IShifterQuery query, AppClock clock, MailSender mail, User user, string month, CancellationToken ct)
    {
        var from = DateOnly.Parse($"{month}-01");
        var to = from.AddMonths(1).AddDays(-1);

        var facts = await FactsAsync(query, user.Id, from, to, clock.Today, ct);

        // A month with nothing in it gets no letter. "You earned nothing in
        // August" is a true sentence nobody needs posted to them.
        if (facts.Days == 0) return;

        // A letter has no page to ask how the person writes money: it writes
        // it the way an account that never opened its settings sees it, in
        // the currency the month was paid in.
        var style = MoneyStyle.Default;
        string Money(decimal value) => Figures.Money(value, facts.Currency, style);
        string Sums(IEnumerable<CurrencyAmount> amounts) => Figures.Sums(amounts, style);

        await mail.SendAsync(
            user.Email!,
            MonthlyLetter.Subject(facts, facts.Mixed ? Sums(facts.EarnedBy!) : Money(facts.Earned)),
            MonthlyLetter.Html(
                facts,
                Money,
                Phrase,
                $"{mail.Origin}/letters/stop?key={user.LetterKey}",
                Sums),
            ct);
    }

    /// <summary>What the letter says about a month: the month as the calendar shows it, beside the month before and
    /// the same month a year earlier, each as the calendar shows that one.</summary>
    public static async Task<MonthlyLetter.Facts> FactsAsync(
        IShifterQuery query, int userId, DateOnly from, DateOnly to, DateOnly today, CancellationToken ct)
    {
        var lastYearFrom = from.AddYears(-1);
        var previousFrom = from.AddMonths(-1);

        // From the same month a year back to this one, with the days around
        // them a weekly or monthly wage is shared over.
        var (contextFrom, contextTo) = PeriodSalary.ContextOf(lastYearFrom, to);

        var days = await query.GetDaysInRangeAsync(userId, contextFrom, contextTo, ct);
        var places = (await query.GetLocationsAsync(userId, true, ct)).ToDictionary(place => place.Id);

        // The calendar's earned for a range, the one figure the screen, the
        // papers and the tax card say: shifts with their premiums, overtime,
        // sales, tips and the share of weekly and monthly wages, less tip-out
        // and deductions. A letter that told somebody on a monthly wage they
        // earned their tips and nothing else would be the most memorable wrong
        // number this app has ever sent; one that disagreed with the screen by
        // the night premium would be the second.
        MonthEarnings[] Lines(DateOnly start, DateOnly end) => Earnings.ByMonth(days, places, start, end, today);

        var lines = Lines(from, to);

        // A place with no code is paid in the app's own currency.
        string[] CodesOf(MonthEarnings[] some)
            => some.Select(line => MoneyStyle.Default.CodeOf(line.Currency)).Distinct().Order(StringComparer.Ordinal).ToArray();

        var codes = CodesOf(lines);
        var mixed = codes.Length > 1;

        // Another month is a yardstick only where it was paid in this
        // month's one currency: hryvnia against złoty is no percentage.
        decimal? Against(DateOnly start, DateOnly end)
        {
            var other = Lines(start, end);
            var total = other.Sum(line => line.Earned);

            return !mixed && total > 0m && CodesOf(other) is var them && (them.Length == 0 || them.SequenceEqual(codes))
                ? total
                : null;
        }

        CurrencyAmount[] By(Func<MonthEarnings, decimal> amount)
            => lines
                .GroupBy(line => MoneyStyle.Default.CodeOf(line.Currency))
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new CurrencyAmount(group.Key, group.Sum(amount)))
                .ToArray();

        var month = days.Where(day => day.Date >= from && day.Date <= to).ToArray();
        var worked = month.Where(day => (day.Shifts ?? []).Any(entry => entry.Worked)).ToArray();

        // A day as the calendar shows it: its own money, premium in it. Its
        // share of a salary is no part of what makes one day better than
        // another.
        var best = worked
            .Select(day => (Date: day.Date.ToString("dd.MM"), Earned: DayTotals.Of(day, places).Earned))
            .OrderByDescending(day => day.Earned)
            .FirstOrDefault();

        return new MonthlyLetter.Facts(
            // The letter is Russian from the subject line down; its month
            // name was whatever the server's culture said, so a box running
            // under en-US posted «September 2026» over Russian prose.
            from.ToString("MMMM yyyy", Figures.Ru),
            lines.Sum(line => line.Earned),
            lines.Sum(line => line.Tips),
            worked.Sum(day =>
                (day.Shifts ?? []).Where(entry => entry.Worked).Sum(entry => entry.PaidDuration.TotalHours)),
            worked.Length,
            // Zero comes back as null, so the letter leaves the comparison out
            // rather than printing a change against nothing.
            Against(lastYearFrom, lastYearFrom.AddMonths(1).AddDays(-1)),
            Against(previousFrom, from.AddDays(-1)),
            // A day at places paid in two currencies has no one sum either.
            best.Earned > 0m && !mixed ? best : null,
            // Days with a shift marked worked and nothing else recorded: no
            // tips, no revenue. The only nag the letter carries.
            worked.Count(day => day.Tips is null && day.Sales is null or []),
            codes.Length == 1 ? codes[0] : null,
            mixed ? By(line => line.Earned) : null,
            mixed ? By(line => line.Tips) : null);
    }

    /// <summary>The letter's own words.</summary>
    private static string Phrase(string key) => key switch
    {
        "Worked" => "Отработано",
        "Of that, tips" => "Из них чаевые",
        "Best day" => "Лучший день",
        "Month before" => "Месяцем раньше",
        "Same month last year" => "Тот же месяц год назад",
        "Days worked but not filled in" => "Смены без записанных чаевых",
        "Stop these letters" => "Больше не присылать",
        "h" => "ч",
        _ => key,
    };

    /// <summary>Twenty-two characters of base32.</summary>
    public static string NewKey()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

        return string.Concat(
            RandomNumberGenerator.GetBytes(22).Select(one => alphabet[one % alphabet.Length]));
    }
}
