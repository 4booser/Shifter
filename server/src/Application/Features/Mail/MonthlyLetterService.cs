using System.Security.Cryptography;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;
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

    private async Task PassAsync(DateTime now, CancellationToken ct)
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
        var clock = scope.ServiceProvider.GetService<AppClock>() ?? new AppClock();
        var month = MonthFor(now);

        var waiting = await db.Users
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
            // trust than a missing one.
            user.MonthlyLetterSent = month;
            user.LetterKey ??= NewKey();

            await db.SaveChangesAsync(ct);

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

        // Formatted by whatever culture the server happens to run under and
        // then patched, and with no currency mark at all: a subject line
        // reading «сентябрь 2026: 359 396» about money. The one formatter this
        // app writes numbers with.
        string Money(decimal value) => Figures.Money(value);

        await mail.SendAsync(
            user.Email!,
            MonthlyLetter.Subject(facts, Money(facts.Earned)),
            MonthlyLetter.Html(
                facts,
                Money,
                Phrase,
                $"{mail.Origin}/letters/stop?key={user.LetterKey}"),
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

        decimal Total(DateOnly start, DateOnly end) => Lines(start, end).Sum(line => line.Earned);

        var lines = Lines(from, to);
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
            Total(lastYearFrom, lastYearFrom.AddMonths(1).AddDays(-1)) is var lastYear && lastYear > 0m
                ? lastYear
                : null,
            Total(previousFrom, from.AddDays(-1)) is var previous && previous > 0m ? previous : null,
            best.Earned > 0m ? best : null,
            // Days with a shift marked worked and nothing else recorded: no
            // tips, no revenue. The only nag the letter carries.
            worked.Count(day => day.Tips is null && day.Sales is null or []));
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
