using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Push;

/// <summary>Wakes once a minute and asks, for every subscribed device, whether its local clock has just crossed its…</summary>
public sealed class PushScheduler : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromMinutes(1);

    /// <summary>How far past the chosen minute a nudge is still worth sending.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>Payday news comes mid-morning, whatever the evening setting says.</summary>
    private static readonly TimeOnly PaydayAt = new(10, 0);

    private readonly IServiceScopeFactory _scopes;
    private readonly PushSender _sender;
    private readonly ILogger<PushScheduler> _logger;

    public PushScheduler(IServiceScopeFactory scopes, PushSender sender, ILogger<PushScheduler> logger)
    {
        _scopes = scopes;
        _sender = sender;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // The browser channel can be switched off and the phones still work:
        // they are separate channels that fail separately, which is the whole
        // reason the tokens live in their own table.

        using var timer = new PeriodicTimer(Period);

        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                if (_sender.Enabled) await PassAsync(DateTimeOffset.UtcNow, ct);

                await PhonesAsync(DateTimeOffset.UtcNow, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Push scheduler pass failed");
            }
        }
    }

    /// <summary>
    /// Takes one kind of notice on one row for today, in a statement of its
    /// own and before anything is sent. The pass used to mark every row in
    /// memory and save the lot at the end, so a subscription removed while it
    /// ran — unsubscribed, or pushed out by a newer browser — failed that one
    /// save, none of the marks landed, and the next pass sent everybody the
    /// same notices again. Now a row that is gone, or that another pass has
    /// already served today, takes nothing, and nothing is sent to it.
    /// </summary>
    private static async Task<bool> ClaimAsync<T>(
        DbSet<T> rows, int id, string sentOn, DateOnly today, CancellationToken ct)
        where T : class
        => await rows
            .Where(row => EF.Property<int>(row, "Id") == id && EF.Property<DateOnly?>(row, sentOn) != today)
            .ExecuteUpdateAsync(set => set.SetProperty(row => EF.Property<DateOnly?>(row, sentOn), today), ct) == 1;

    /// <summary>
    /// Takes the day's mark for one kind of notice, then prepares and sends
    /// it. The mark is taken first so that two passes never both send, but
    /// the notice is only worked out after that, from the database, and that
    /// work can fail. A failure used to leave the mark standing: the timer
    /// caught the exception, every later pass that day saw the mark, and the
    /// notice was never sent. Now the mark goes back to what it was, as long
    /// as it is still the one this pass took, the row stays alive, and the
    /// pass carries on with the next notice and the next row; a later minute
    /// inside the window tries again. A stopping host is not a failure of
    /// the notice, so the mark it leaves stays.
    /// </summary>
    /// <returns>False only when the sender found the address gone.</returns>
    private async Task<bool> NoticeAsync<T>(
        DbSet<T> rows,
        int id,
        string sentOn,
        DateOnly? before,
        DateOnly today,
        Func<Task<bool>> send,
        CancellationToken ct)
        where T : class
    {
        if (!await ClaimAsync(rows, id, sentOn, today, ct)) return true;

        try
        {
            return await send();
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(exception, "Push notice {Notice} for {Row} {Id} failed before it was sent", sentOn, typeof(T).Name, id);

            await rows
                .Where(row => EF.Property<int>(row, "Id") == id && EF.Property<DateOnly?>(row, sentOn) == today)
                .ExecuteUpdateAsync(set => set.SetProperty(row => EF.Property<DateOnly?>(row, sentOn), before), ct);

            return true;
        }
    }

    /// <summary>One pass over the browsers, for the timer and for a test.</summary>
    public async Task PassAsync(DateTimeOffset now, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        var subscriptions = await db.PushSubscriptions
            .AsNoTracking()
            .Where(s => s.NotifyTomorrow || s.NotifyUnclosed || s.NotifyPayday || s.NotifyDigest
                || s.NotifyOvertime || s.NotifyDocuments)
            .ToListAsync(ct);

        foreach (var subscription in subscriptions)
        {
            TimeZoneInfo zone;

            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(subscription.TimeZone);
            }
            catch (TimeZoneNotFoundException)
            {
                continue;
            }

            var localNow = TimeZoneInfo.ConvertTime(now, zone);
            var today = DateOnly.FromDateTime(localNow.Date);

            if (!TimeOnly.TryParse(subscription.NotifyAt, out var at)) continue;

            var sinceChosen = localNow.TimeOfDay - at.ToTimeSpan();
            var chosenOpen = sinceChosen >= TimeSpan.Zero && sinceChosen <= Window;

            var sinceMorning = localNow.TimeOfDay - PaydayAt.ToTimeSpan();
            var morningOpen = sinceMorning >= TimeSpan.Zero && sinceMorning <= Window;

            var dead = false;

            // The evening pair, at the chosen minute: a nudge at 3 a.m. helps
            // nobody, hence the window.
            if (chosenOpen && subscription.NotifyTomorrow && subscription.TomorrowSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.TomorrowSentOn), subscription.TomorrowSentOn, today,
                    () => SendTomorrowAsync(db, subscription, today.AddDays(1), ct), ct);
            }

            if (!dead && chosenOpen && subscription.NotifyUnclosed && subscription.UnclosedSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.UnclosedSentOn), subscription.UnclosedSentOn, today,
                    () => SendUnclosedAsync(db, subscription, today.AddDays(-1), ct), ct);
            }

            if (!dead && morningOpen && subscription.NotifyPayday && subscription.PaydaySentOn != today)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.PaydaySentOn), subscription.PaydaySentOn, today,
                    () => SendPaydayAsync(scope.ServiceProvider, subscription, today, ct), ct);
            }

            if (!dead
                && chosenOpen
                && subscription.NotifyDigest
                && localNow.DayOfWeek == DayOfWeek.Sunday
                && subscription.DigestSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.DigestSentOn), subscription.DigestSentOn, today,
                    () => SendDigestAsync(scope.ServiceProvider, subscription, today, ct), ct);
            }

            // The overtime guard rides the evening slot too: a warning about
            // this week is only useful while the week can still be changed.
            if (!dead
                && chosenOpen
                && subscription.NotifyOvertime
                && subscription.OvertimeSentOn != today
                && localNow.DayOfWeek is not DayOfWeek.Sunday)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.OvertimeSentOn), subscription.OvertimeSentOn, today,
                    () => SendOvertimeAsync(scope.ServiceProvider, subscription, today, ct), ct);
            }

            // The morning slot, because renewing a document is a daytime
            // errand: a clinic that closes at five is no use to somebody told
            // about it at nine in the evening.
            if (!dead
                && morningOpen
                && subscription.NotifyDocuments
                && subscription.DocumentsSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.PushSubscriptions, subscription.Id, nameof(PushSubscription.DocumentsSentOn), subscription.DocumentsSentOn, today,
                    () => SendDocumentsAsync(scope.ServiceProvider, subscription, today, ct), ct);
            }

            // By its id, and a row already gone is no failure: whatever
            // removed it wanted the same.
            if (dead)
                await db.PushSubscriptions.Where(row => row.Id == subscription.Id).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>The same pass, for phones, for the timer and for a test.</summary>
    public async Task PhonesAsync(DateTimeOffset now, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        var phones = scope.ServiceProvider.GetRequiredService<ExpoPushSender>();

        var devices = await db.DeviceTokens
            .AsNoTracking()
            .Where(device => device.NotifyTomorrow || device.NotifyPayday || device.NotifyUnclosed)
            .ToListAsync(ct);

        foreach (var device in devices)
        {
            TimeZoneInfo zone;

            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(device.TimeZone);
            }
            catch (TimeZoneNotFoundException)
            {
                continue;
            }

            var localNow = TimeZoneInfo.ConvertTime(now, zone);
            var today = DateOnly.FromDateTime(localNow.Date);

            if (!TimeOnly.TryParse(device.NotifyAt, out var at)) continue;

            var sinceChosen = localNow.TimeOfDay - at.ToTimeSpan();
            var chosenOpen = sinceChosen >= TimeSpan.Zero && sinceChosen <= Window;

            var sinceMorning = localNow.TimeOfDay - PaydayAt.ToTimeSpan();
            var morningOpen = sinceMorning >= TimeSpan.Zero && sinceMorning <= Window;

            var dead = false;

            if (chosenOpen && device.NotifyTomorrow && device.TomorrowSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.DeviceTokens, device.Id, nameof(DeviceToken.TomorrowSentOn), device.TomorrowSentOn, today,
                    () => PhoneTomorrowAsync(db, phones, device, today.AddDays(1), ct), ct);
            }

            if (!dead && morningOpen && device.NotifyPayday && device.PaydaySentOn != today)
            {
                dead = !await NoticeAsync(
                    db.DeviceTokens, device.Id, nameof(DeviceToken.PaydaySentOn), device.PaydaySentOn, today,
                    () => PhonePaydayAsync(scope.ServiceProvider, phones, device, today, ct), ct);
            }

            if (!dead && chosenOpen && device.NotifyUnclosed && device.UnclosedSentOn != today)
            {
                dead = !await NoticeAsync(
                    db.DeviceTokens, device.Id, nameof(DeviceToken.UnclosedSentOn), device.UnclosedSentOn, today,
                    () => PhoneUnclosedAsync(db, phones, device, today.AddDays(-1), ct), ct);
            }

            if (dead)
                await db.DeviceTokens.Where(row => row.Id == device.Id).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>True while the token is alive; a quiet day also counts.</summary>
    private async Task<bool> PhoneTomorrowAsync(
        ShifterDbContext db,
        ExpoPushSender phones,
        DeviceToken device,
        DateOnly tomorrow,
        CancellationToken ct)
    {
        var shifts = await db.DayShifts
            .Where(entry => entry.Day!.UserId == device.UserId && entry.Day.Date == tomorrow && !entry.Worked)
            .Include(entry => entry.Shift)
            .OrderBy(entry => entry.StartTime)
            .ToListAsync(ct);

        if (shifts.Count == 0) return true;

        var first = shifts[0];
        var name = first.Shift?.Name ?? "";
        var times = $"{first.StartTime:HH\\:mm}–{first.EndTime:HH\\:mm}";

        var (title, body) = device.Language switch
        {
            "ru" => ("Завтра смена", $"{name} · {times}"),
            "uk" => ("Завтра зміна", $"{name} · {times}"),
            _ => ("You work tomorrow", $"{name} · {times}"),
        };

        if (shifts.Count > 1)
        {
            body += device.Language switch
            {
                "ru" => $" и ещё {shifts.Count - 1}",
                "uk" => $" і ще {shifts.Count - 1}",
                _ => $" and {shifts.Count - 1} more",
            };
        }

        // The category is what puts "start the shift" on the lock screen. A
        // phone that never registered it simply gets the notification without
        // buttons, which is exactly what it got before.
        return await phones.SendAsync(device.Token, title, body, "/", ct, "shift");
    }

    /// <summary>Money landing today, for a phone.</summary>
    private async Task<bool> PhonePaydayAsync(
        IServiceProvider services,
        ExpoPushSender phones,
        DeviceToken device,
        DateOnly today,
        CancellationToken ct)
    {
        var reconciliation = services.GetRequiredService<IReconciliationHandler>();
        var schedule = await reconciliation.BuildAsync(
            device.UserId, today.AddDays(-31), today.AddDays(1), ct);

        var due = schedule.periods
            .Where(row => row.due_on == today && row.paid == 0 && row.expected > 0)
            .ToArray();

        if (due.Length == 0) return true;

        var amount = PaydayAmount(due, device.Language);
        var names = string.Join(", ", due.Select(row => row.location_name).Distinct());

        var (title, body) = device.Language switch
        {
            "ru" => ("Сегодня зарплата", $"{names}: ~{amount}. Придут деньги — запишите выплату."),
            "uk" => ("Сьогодні зарплата", $"{names}: ~{amount}. Прийдуть гроші — запишіть виплату."),
            _ => ("Payday", $"{names}: ~{amount}. When it lands, record the payout."),
        };

        return await phones.SendAsync(device.Token, title, body, "/payouts", ct, "payday");
    }

    /// <summary>True while the subscription is alive; a quiet day also counts.</summary>
    private async Task<bool> SendTomorrowAsync(
        ShifterDbContext db,
        PushSubscription subscription,
        DateOnly tomorrow,
        CancellationToken ct)
    {
        var shifts = await db.DayShifts
            .Where(entry => entry.Day!.UserId == subscription.UserId && entry.Day.Date == tomorrow && !entry.Worked)
            .Include(entry => entry.Shift)
            .OrderBy(entry => entry.StartTime)
            .ToListAsync(ct);

        if (shifts.Count == 0) return true;

        var first = shifts[0];
        var name = first.Shift?.Name ?? "";
        var times = $"{first.StartTime:HH\\:mm}–{first.EndTime:HH\\:mm}";

        var (title, body) = subscription.Language switch
        {
            "ru" => ("Завтра смена", $"{name} · {times}"),
            "uk" => ("Завтра зміна", $"{name} · {times}"),
            _ => ("You work tomorrow", $"{name} · {times}"),
        };

        if (shifts.Count > 1)
        {
            body += subscription.Language switch
            {
                "ru" => $" и ещё {shifts.Count - 1}",
                "uk" => $" і ще {shifts.Count - 1}",
                _ => $" and {shifts.Count - 1} more",
            };
        }

        return await _sender.SendAsync(subscription, title, body, "/dashboard");
    }

    /// <summary>Money landing today, summed across places due on the date.</summary>
    private async Task<bool> SendPaydayAsync(
        IServiceProvider services,
        PushSubscription subscription,
        DateOnly today,
        CancellationToken ct)
    {
        var reconciliation = services.GetRequiredService<IReconciliationHandler>();
        var schedule = await reconciliation.BuildAsync(
            subscription.UserId, today.AddDays(-31), today.AddDays(1), ct);

        var due = schedule.periods
            .Where(row => row.due_on == today && row.paid == 0 && row.expected > 0)
            .ToArray();

        if (due.Length == 0) return true;

        var amount = PaydayAmount(due, subscription.Language);
        var names = string.Join(", ", due.Select(row => row.location_name).Distinct());

        var (title, body) = subscription.Language switch
        {
            "ru" => ("Сегодня зарплата", $"{names}: ~{amount}. Придут деньги — запишите выплату."),
            "uk" => ("Сьогодні зарплата", $"{names}: ~{amount}. Прийдуть гроші — запишіть виплату."),
            _ => ("Payday", $"{names}: ~{amount}. When it lands, record the payout."),
        };

        return await _sender.SendAsync(subscription, title, body, "/payouts");
    }

    /// <summary>What lands on a payday: a sum per currency, so złoty and hryvnia due on one day are never one figure.</summary>
    // A push has no page to ask how the person writes money, so it writes it
    // the way an account that never opened its settings sees it, in the
    // language the device or browser registered with.
    public static string PaydayAmount(IEnumerable<PayPeriodDto> due, string? language)
        => Figures.Sums(
            due.Select(row => new CurrencyAmount(row.currency, row.expected)),
            MoneyStyle.Default.In(language));

    /// <summary>The week's money, and how it moved against the week before. A move is a ratio of two sums in one currency; a week in two, or a week in another currency than the one before, has none.</summary>
    public static (string Earned, string Trend) WeekMoney(DaysDto week, DaysDto before, string? language)
    {
        var style = MoneyStyle.Default.In(language);
        var earned = RangeMoney.Earned(week, style);
        var now = RangeMoney.PurseOf(week, style);
        var then = RangeMoney.PurseOf(before, style);

        if (now is null || then is null || before.total_earned <= 0) return (earned, "");

        // A week with no places worked has no currency of its own, and reads
        // as the one before it did.
        if (now.Currency is not null && then.Currency is not null && now.Currency != then.Currency) return (earned, "");

        var change = (double)((week.total_earned / before.total_earned - 1m) * 100m);

        return (earned, change >= 1 ? $" (+{change:F0}%)" : change <= -1 ? $" ({change:F0}%)" : "");
    }

    /// <summary>The finished week in one line, with last week as the yardstick.</summary>
    private async Task<bool> SendDigestAsync(
        IServiceProvider services,
        PushSubscription subscription,
        DateOnly sunday,
        CancellationToken ct)
    {
        var daysHandler = services.GetRequiredService<IDayHandler>();
        var monday = sunday.AddDays(-6);
        var week = await daysHandler.ListAsync(subscription.UserId, monday, sunday, ct);

        if (week.total_earned <= 0 && week.days_worked == 0) return true;

        var before = await daysHandler.ListAsync(
            subscription.UserId, monday.AddDays(-7), sunday.AddDays(-7), ct);

        var (earned, trend) = WeekMoney(week, before, subscription.Language);
        var hours = Math.Round(week.hours);

        var (title, body) = subscription.Language switch
        {
            // A week with one shift in it said «1 смен» in a notification.
            "ru" => ("Итог недели", $"{week.days_worked} {Telegram.TelegramCommands.Plural(week.days_worked, "смена", "смены", "смен")} · {hours} ч · {earned}{trend}"),
            "uk" => ("Підсумок тижня", $"{week.days_worked} {Telegram.TelegramCommands.Plural(week.days_worked, "зміна", "зміни", "змін")} · {hours} год · {earned}{trend}"),
            _ => ("Your week", $"{week.days_worked} shifts · {hours} h · {earned}{trend}"),
        };

        return await _sender.SendAsync(subscription, title, body, "/stats");
    }

    /// <summary>"38 of 40 hours this week." Silent until the last fifth of the threshold, silent again once the line is…</summary>
    private async Task<bool> SendOvertimeAsync(
        IServiceProvider services,
        PushSubscription subscription,
        DateOnly today,
        CancellationToken ct)
    {
        var daysHandler = services.GetRequiredService<IDayHandler>();
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var week = await daysHandler.ListAsync(subscription.UserId, monday, today, ct);

        // The threshold belongs to the place that is being worked most this
        // week; with no places configured there is nothing to guard.
        var busiest = week.by_location.OrderByDescending(place => place.hours).FirstOrDefault();

        if (busiest is null || busiest.hours <= 0) return true;

        var locations = services.GetRequiredService<Shifter.Infrastructure.Repositories.Interfaces.IShifterQuery>();
        var places = await locations.GetLocationsAsync(subscription.UserId, true, ct);
        var place = places.FirstOrDefault(row => row.Id == busiest.location_id);
        var threshold = place?.OvertimeWeeklyHours ?? 40;

        if (OvertimeWatch.Judge(week.hours, threshold) != OvertimeWatch.Verdict.Approaching) return true;

        var worked = Math.Round(week.hours);
        var (title, body) = subscription.Language switch
        {
            "ru" => ("Неделя подходит к порогу", $"{worked} из {threshold:0} ч. Дальше идут переработки."),
            "uk" => ("Тиждень підходить до порогу", $"{worked} із {threshold:0} год. Далі йдуть переробки."),
            _ => ("Close to the weekly limit", $"{worked} of {threshold:0} h. Past that it is overtime."),
        };

        return await _sender.SendAsync(subscription, title, body, "/stats");
    }

    /// <summary>A paper running out.</summary>
    private async Task<bool> SendDocumentsAsync(
        IServiceProvider services,
        PushSubscription subscription,
        DateOnly today,
        CancellationToken ct)
    {
        var documents = services.GetRequiredService<DocumentHandler>();
        // Counted from the date this browser's clock says, the one the
        // morning slot was opened by.
        var mine = await documents.ListAsync(subscription.UserId, today, ct);

        var worst = mine
            .Where(document => document.state is "expired" or "urgent" or "soon")
            .OrderBy(document => document.days_left)
            .FirstOrDefault();

        if (worst is null) return true;

        // Only on the days the state actually changes, or every day once it is
        // gone. Otherwise this is a daily nag for a month.
        bool sayIt = worst.state == "expired"
            || worst.days_left == DocumentRules.WarnDays
            || worst.days_left == DocumentRules.UrgentDays;

        if (!sayIt) return true;

        var (title, body) = (worst.state, subscription.Language) switch
        {
            ("expired", "ru") => ("Документ просрочен", $"«{worst.name}» закончился. На смену могут не пустить."),
            ("expired", "uk") => ("Документ прострочено", $"«{worst.name}» скінчився. На зміну можуть не пустити."),
            ("expired", _) => ("A document has expired", $"“{worst.name}” has run out. It can cost you a shift."),
            (_, "ru") => ("Документ скоро закончится", $"«{worst.name}» — осталось {worst.days_left} дн."),
            (_, "uk") => ("Документ скоро скінчиться", $"«{worst.name}» — лишилося {worst.days_left} дн."),
            (_, _) => ("A document runs out soon", $"“{worst.name}” — {worst.days_left} days left."),
        };

        return await _sender.SendAsync(subscription, title, body, "/account");
    }

    /// <summary>The web nudge's phone twin — and it opens the day itself.</summary>
    private async Task<bool> PhoneUnclosedAsync(
        ShifterDbContext db,
        ExpoPushSender phones,
        DeviceToken device,
        DateOnly yesterday,
        CancellationToken ct)
    {
        var day = await db.Days
            .Include(entry => entry.Shifts)
            .Include(entry => entry.Sales)
            .FirstOrDefaultAsync(
                entry => entry.UserId == device.UserId && entry.Date == yesterday,
                ct);

        var worked = day?.Shifts?.Any(entry => entry.Worked) == true;
        var closed = (day?.Tips ?? 0) != 0 || (day?.TipsCash ?? 0) != 0 || day?.Sales is { Count: > 0 };

        if (!worked || closed) return true;

        var (title, body) = device.Language switch
        {
            "ru" => ("Вчерашний день не закрыт", "Смена записана, а чаевых и продаж нет. Впишите, пока помните."),
            "uk" => ("Вчорашній день не закрито", "Зміну записано, а чайових і продажів немає. Впишіть, поки пам’ятаєте."),
            _ => ("Yesterday is still open", "The shift is there, but no tips or sales. Add them while you remember."),
        };

        return await phones.SendAsync(device.Token, title, body, $"/day/{yesterday:yyyy-MM-dd}", ct);
    }

    private async Task<bool> SendUnclosedAsync(
        ShifterDbContext db,
        PushSubscription subscription,
        DateOnly yesterday,
        CancellationToken ct)
    {
        var day = await db.Days
            .Include(entry => entry.Shifts)
            .Include(entry => entry.Sales)
            .FirstOrDefaultAsync(
                entry => entry.UserId == subscription.UserId && entry.Date == yesterday,
                ct);

        var worked = day?.Shifts?.Any(entry => entry.Worked) == true;
        var closed = (day?.Tips ?? 0) != 0 || (day?.TipsCash ?? 0) != 0 || day?.Sales is { Count: > 0 };

        if (!worked || closed) return true;

        var (title, body) = subscription.Language switch
        {
            "ru" => ("Вчерашний день не закрыт", "Смена записана, а чаевых и продаж нет. Впишите, пока помните."),
            "uk" => ("Вчорашній день не закрито", "Зміну записано, а чайових і продажів немає. Впишіть, поки пам’ятаєте."),
            _ => ("Yesterday is still open", "The shift is there, but no tips or sales. Add them while you remember."),
        };

        return await _sender.SendAsync(subscription, title, body, "/dashboard");
    }
}
