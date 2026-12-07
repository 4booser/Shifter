using Microsoft.EntityFrameworkCore;
using Npgsql;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Infrastructure.Repositories.Commands;

public class ShifterCommand : IShifterCommand
{
    public async Task AddGoalCheerAsync(GoalCheer cheer, CancellationToken ct)
    {
        await _db.GoalCheers.AddAsync(cheer, ct);
        await _db.SaveChangesAsync(ct);
    }

    private readonly ShifterDbContext _db;

    public ShifterCommand(ShifterDbContext db) => _db = db;

    public async Task<bool> AddDayAsync(Day day, CancellationToken ct)
    {
        await _db.AddAsync(day, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<bool> AddShiftAsync(Shift shift, CancellationToken ct)
    {
        await _db.Shifts.AddAsync(shift, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<bool> AddSalesAsync(Sales sales, CancellationToken ct)
    {
        await _db.Sales.AddAsync(sales, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<bool> AddLocationAsync(Location location, CancellationToken ct)
    {
        await _db.Locations.AddAsync(location, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<int> CountShiftsAtLocationAsync(int locationId, CancellationToken ct)
    {
        return await _db.Shifts.CountAsync(shift => shift.LocationId == locationId, ct);
    }

    public async Task DeleteLocationAsync(Location location, CancellationToken ct)
    {
        _db.Locations.Remove(location);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DetachShiftsFromLocationAsync(int locationId, CancellationToken ct)
    {
        // The templates outlive the place: a shift with no location still has
        // its own hours and rate, and deleting them alongside would take the
        // days they sit on with them.
        await _db.Shifts
            .Where(shift => shift.LocationId == locationId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.LocationId, _ => null), ct);
    }

    public async Task<int> CountSalesUsageAsync(int salesId, CancellationToken ct)
    {
        return await _db.DaySales.CountAsync(entry => entry.SalesId == salesId, ct);
    }

    public async Task DeleteSalesAsync(Sales sales, CancellationToken ct)
    {
        _db.Sales.Remove(sales);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> AddGoalAsync(Goal item, CancellationToken ct)
    {
        await _db.Goals.AddAsync(item, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task UpdateGoalAsync(Goal item, CancellationToken ct)
        => await _db.SaveChangesAsync(ct);

    public async Task DeleteGoalAsync(Goal item, CancellationToken ct)
    {
        _db.Goals.Remove(item);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<Event> AddEventAsync(Event item, CancellationToken ct)
    {
        if (item.ClientId is not Guid key)
        {
            await _db.Events.AddAsync(item, ct);
            await _db.SaveChangesAsync(ct);

            return item;
        }

        Event? made = await _db.Events
            .FirstOrDefaultAsync(row => row.UserId == item.UserId && row.ClientId == key, ct);

        if (made is not null) return made;

        try
        {
            await _db.Events.AddAsync(item, ct);
            await _db.SaveChangesAsync(ct);

            return item;
        }
        catch (DbUpdateException error)
            when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // The same write, sent twice at once, and the other copy landed
            // first: that one is the answer to both.
            _db.Entry(item).State = EntityState.Detached;

            return await _db.Events
                .AsNoTracking()
                .FirstAsync(row => row.UserId == item.UserId && row.ClientId == key, ct);
        }
    }

    public async Task DeleteEventAsync(Event item, CancellationToken ct)
    {
        _db.Events.Remove(item);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> AddExpenseRuleAsync(ExpenseRule rule, CancellationToken ct)
    {
        await _db.ExpenseRules.AddAsync(rule, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task DeleteExpenseRuleAsync(ExpenseRule rule, CancellationToken ct)
    {
        // The expenses somebody already confirmed stay. Stopping a travel pass
        // in June must not remove the five months of it that were paid.
        await _db.Expenses
            .Where(expense => expense.RuleId == rule.Id)
            .ExecuteUpdateAsync(row => row.SetProperty(expense => expense.RuleId, (int?)null), ct);

        _db.ExpenseRules.Remove(rule);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> AddEventTemplateAsync(EventTemplate item, CancellationToken ct)
    {
        await _db.EventTemplates.AddAsync(item, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task DeleteEventTemplateAsync(EventTemplate item, CancellationToken ct)
    {
        // The events that came from it keep their own name, colour, times and
        // cost — losing the palette entry must not blank out last spring.
        await _db.Events
            .Where(row => row.TemplateId == item.Id)
            .ExecuteUpdateAsync(row => row.SetProperty(entry => entry.TemplateId, (int?)null), ct);

        _db.EventTemplates.Remove(item);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> AddExpenseAsync(WorkExpense expense, CancellationToken ct)
    {
        await _db.Expenses.AddAsync(expense, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task DeleteExpenseAsync(WorkExpense expense, CancellationToken ct)
    {
        _db.Expenses.Remove(expense);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> AddPayoutAsync(Payout payout, CancellationToken ct)
    {
        await _db.Payouts.AddAsync(payout, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task DeletePayoutAsync(Payout payout, CancellationToken ct)
    {
        _db.Payouts.Remove(payout);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> WipePayoutsAsync(int userId, CancellationToken ct)
    {
        // Settlements go with the payments: a period marked «paid, споримся
        // закончили» over a payment that no longer exists would be a ghost
        // verdict — the clean slate has to be actually clean.
        await _db.Set<PeriodSettlement>()
            .Where(settlement => settlement.UserId == userId)
            .ExecuteDeleteAsync(ct);

        return await _db.Payouts
            .Where(payout => payout.UserId == userId)
            .ExecuteDeleteAsync(ct);
    }

    public async Task SettlePeriodAsync(
        int userId, int locationId, DateOnly periodFrom, string stream,
        string? kind, string? note, CancellationToken ct)
    {
        PeriodSettlement? existing = await _db.PeriodSettlements.FirstOrDefaultAsync(
            entry => entry.UserId == userId
                && entry.LocationId == locationId
                && entry.PeriodFrom == periodFrom
                && entry.Stream == stream,
            ct);

        // No kind means "reopen it": the line was drawn by mistake, or the
        // conversation with the place started again.
        if (kind is null)
        {
            if (existing is not null) _db.PeriodSettlements.Remove(existing);
        }
        else if (existing is null)
        {
            _db.PeriodSettlements.Add(new PeriodSettlement
            {
                UserId = userId,
                LocationId = locationId,
                PeriodFrom = periodFrom,
                Stream = stream,
                Kind = kind,
                Note = note,
            });
        }
        else
        {
            existing.Kind = kind;
            existing.Note = note;
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        await _db.SaveChangesAsync(ct);
    }

    public Task<Day[]> ApplyColourAsync(
        int userId,
        Dictionary<DateOnly, string?> colours,
        CancellationToken ct)
        => OnceMoreAsync(() => PaintColoursAsync(userId, colours, ct), () => { });

    private async Task<Day[]> PaintColoursAsync(
        int userId,
        Dictionary<DateOnly, string?> colours,
        CancellationToken ct)
    {
        DateOnly[] dates = colours.Keys.ToArray();

        Day[] existing = await _db.Days
            .Include(day => day.Shifts)
            .Include(day => day.Sales)
            .Where(day => day.UserId == userId && dates.Contains(day.Date))
            .ToArrayAsync(ct);

        Dictionary<DateOnly, Day> byDate = existing.ToDictionary(day => day.Date);
        List<Day> touched = [];

        foreach ((DateOnly date, string? colour) in colours)
        {
            if (!byDate.TryGetValue(date, out Day? day))
            {
                // Clearing a colour off a day that was never recorded has
                // nothing to clear, and creating an empty row to hold a null
                // would fill the calendar with days that say nothing.
                if (colour is null) continue;

                day = new Day { UserId = userId, Date = date };

                await _db.Days.AddAsync(day, ct);
                byDate[date] = day;
            }
            else if (day.Colour != colour)
            {
                // A colour is a change to the day like any other. Left where
                // it was, a screen holding the day from before saved it whole
                // and quietly put the old colour back.
                day.Version++;
            }

            day.Colour = colour;
            touched.Add(day);
        }

        await _db.SaveChangesAsync(ct);

        return touched.ToArray();
    }

    public Task<StruckDay[]> ApplyShiftAsync(
        int userId,
        DateOnly[] dates,
        Shift shift,
        bool add,
        DateTime utcNow,
        TimeZoneInfo zone,
        CancellationToken ct)
        => OnceMoreAsync(() => StrokeAsync(userId, dates, shift, add, utcNow, zone, ct), () => { });

    private async Task<StruckDay[]> StrokeAsync(
        int userId,
        DateOnly[] dates,
        Shift shift,
        bool add,
        DateTime utcNow,
        TimeZoneInfo zone,
        CancellationToken ct)
    {
        Day[] existing = await _db.Days
            .Include(day => day.Shifts)
            .Include(day => day.Sales)
            .Where(day => day.UserId == userId && dates.Contains(day.Date))
            .ToArrayAsync(ct);

        Dictionary<DateOnly, Day> byDate = existing.ToDictionary(day => day.Date);
        List<StruckDay> touched = [];

        foreach (DateOnly date in dates.Distinct())
        {
            bool made = false;

            if (!byDate.TryGetValue(date, out Day? day))
            {
                // Removing from a day that does not exist is a no-op rather
                // than a reason to create an empty row.
                if (!add) continue;

                day = new Day { UserId = userId, Date = date, Shifts = [] };
                made = true;

                await _db.Days.AddAsync(day, ct);
                byDate[date] = day;
            }

            day.Shifts ??= [];

            bool changed;

            if (add)
            {
                changed = day.Shifts.All(entry => entry.ShiftId != shift.Id);

                if (changed) day.Shifts.Add(DayShift.Painted(shift, date, utcNow, zone));
            }
            else
            {
                List<DayShift> going = day.Shifts
                    .Where(entry => entry.ShiftId == shift.Id)
                    .ToList();

                changed = going.Count > 0;

                _db.DayShifts.RemoveRange(going);
                day.Shifts.RemoveAll(entry => entry.ShiftId == shift.Id);
            }

            // A person's stroke reaching a day. A screen still holding the old
            // version saves the day whole, and would take the paint off again
            // with no 409 to stop it. A stroke that lands on nothing moves
            // nothing, and a row made here starts at one like any other.
            if (changed && !made) day.Version++;

            touched.Add(new StruckDay(day, changed));
        }

        // One save for the whole batch: a drag across a month is one round trip
        // and one transaction, not thirty of each.
        await _db.SaveChangesAsync(ct);

        return touched.ToArray();
    }

    public async Task RetimePlannedAsync(Shift before, Shift after, DateOnly today, CancellationToken ct)
    {
        DayShift[] waiting = await _db.DayShifts
            .Include(entry => entry.Day)
            .Where(entry => entry.ShiftId == after.Id
                && !entry.Worked
                && entry.Day!.Date >= today)
            .ToArrayAsync(ct);

        foreach (DayShift entry in waiting)
        {
            // Bumped so a panel open on the old hours is asked to reload
            // rather than saving a day that has moved under it.
            if (DayShiftEdit.FollowHours(entry, entry.Day!.Date, today, before, after))
                entry.Day.Version++;
        }
    }

    public Task<Day> MergeDaySalesAsync(
        int userId,
        DaySalesMerge incoming,
        CancellationToken ct)
        => OnceMoreAsync(
            () => WriteDaySalesAsync(userId, incoming, ct),
            () => incoming.Sales.ForEach(Fresh));

    private async Task<Day> WriteDaySalesAsync(
        int userId,
        DaySalesMerge incoming,
        CancellationToken ct)
    {
        Day day = await LoadOrStartDayAsync(userId, incoming.Date, ct);

        // Only what arrived. A delivery of tips alone leaves the note, the
        // colour and the cash split exactly as the person left them.
        if (incoming.Tips is not null) day.Tips = incoming.Tips;
        if (incoming.TipsCash is not null) day.TipsCash = incoming.TipsCash;
        if (incoming.Deductions is not null) day.Deductions = incoming.Deductions;
        if (incoming.Note is not null) day.Note = incoming.Note;

        day.Sales ??= [];

        foreach (DaySale entry in incoming.Sales)
        {
            DaySale? existing = day.Sales.FirstOrDefault(row => row.SalesId == entry.SalesId);

            // Nothing sold is how a correction removes a line: a till that
            // resends a day without an item means the item was voided.
            if (entry.Quantity <= 0)
            {
                if (existing is null) continue;

                _db.DaySales.Remove(existing);
                day.Sales.Remove(existing);

                continue;
            }

            if (existing is null)
            {
                day.Sales.Add(entry);

                continue;
            }

            // Same as a day saved by hand: the delivery says how many, never
            // how much, and a line keeps the price it was first sold at.
            existing.Quantity = entry.Quantity;
        }

        if (incoming.Replace)
        {
            int[] sent = incoming.Sales.Select(entry => entry.SalesId).ToArray();

            List<DaySale> going = day.Sales
                .Where(row => !sent.Contains(row.SalesId))
                .ToList();

            _db.DaySales.RemoveRange(going);
            day.Sales.RemoveAll(row => !sent.Contains(row.SalesId));
        }

        BumpIfChanged(day);

        await _db.SaveChangesAsync(ct);

        return day;
    }

    public Task<Day> MergeDayShiftAsync(
        int userId,
        DateOnly date,
        DayShift placement,
        MergeTerms terms,
        CancellationToken ct)
        => OnceMoreAsync(
            () => WriteDayShiftAsync(userId, date, placement, terms, ct),
            () => Fresh(placement));

    private async Task<Day> WriteDayShiftAsync(
        int userId,
        DateOnly date,
        DayShift placement,
        MergeTerms terms,
        CancellationToken ct)
    {
        Day day = await LoadOrStartDayAsync(userId, date, ct);

        day.Shifts ??= [];

        DayShift? existing = day.Shifts
            .FirstOrDefault(entry => entry.ShiftId == placement.ShiftId);

        // The house rule, as on any save. Most routes hand over the template's
        // own break, so without this a delivery would give back the minutes a
        // close took, and the next tip typed would take them again.
        Location? place = await _db.Shifts
            .AsNoTracking()
            .Where(shift => shift.Id == placement.ShiftId)
            .Select(shift => shift.Location)
            .FirstOrDefaultAsync(ct);

        if (existing is null)
        {
            placement.BreakMinutes = placement.BreakUnder(place);
            day.Shifts.Add(placement);

            BumpIfChanged(day);

            await _db.SaveChangesAsync(ct);

            return day;
        }

        // Corrected in place rather than replaced, so anything hanging off the
        // placement — a cover offer, the crew's view of it — survives a second
        // delivery of the same shift.
        bool closed = existing.AutoClosedAtUtc is not null;

        // Measured on the clock the delivery was, so its hours and the house
        // break are real ones on the night the clocks change.
        existing.On(date, placement.Clock.Zone);

        // Read off the hours that earned it, before they move.
        int ownBreak = existing.OwnBreak(place);

        // Edges the close copied from the plan go with the plan they came
        // from: left behind they outrank the hours just delivered, which would
        // show on the entry and never reach the pay. Real ones stay, unless
        // this merge brought real ones of its own.
        bool endMoves = closed && existing.ActualEnd == existing.EndTime;

        TimeOnly? actualStart = closed && existing.ActualStart == existing.StartTime
            ? placement.StartTime
            : existing.ActualStart;
        TimeOnly? actualEnd = endMoves ? placement.EndTime : existing.ActualEnd;

        // A count says how long and was worked out from the template's start,
        // so where a real start stays it runs from there, or the pay would be
        // out by however far the two sit apart.
        if (terms.Counted && endMoves && actualStart is TimeOnly began)
            actualEnd = placement.Clock.WallAfter(began, placement.Duration);

        // Real edges at both ends are what the pay reads, and a count moves
        // neither: its end never became the shift's, so its break has no claim.
        bool edgesHold = !endMoves && actualStart is not null && actualEnd is not null;

        existing.SalaryPeriod = placement.SalaryPeriod;
        existing.SalaryAmount = placement.SalaryAmount;
        existing.StartTime = placement.StartTime;
        existing.EndTime = placement.EndTime;
        existing.ActualStart = placement.ActualStart ?? actualStart;
        existing.ActualEnd = placement.ActualEnd ?? actualEnd;

        // A template's break says what is usual and no more, so it cannot
        // shorten a break somebody actually took: that would raise the pay of
        // a shift for being finished from the bot. One the route delivered is
        // a statement about this shift and stands, either way, and so does one
        // a count was worked out on wherever that count sets the end.
        existing.BreakMinutes = terms.BreakStated || (terms.Counted && !edgesHold)
            ? placement.BreakMinutes
            : Math.Max(ownBreak, placement.BreakMinutes);
        existing.BreakMinutes = existing.BreakUnder(place);

        // A close stands until a person answers it, the rule DayShiftEdit keeps
        // for saves. Lowered here the pay would go with no word to anyone, and
        // the stamp would keep the job from ever giving it back. A route that
        // only plans time has no answer to give either: a shift finished by
        // hand stays worked when the rota entry for it is accepted afterwards.
        existing.Worked = placement.Worked || ((closed || terms.PlanOnly) && existing.Worked);

        BumpIfChanged(day);

        await _db.SaveChangesAsync(ct);

        return day;
    }

    /// <summary>Moves the version when a merge left the day other than it was read.</summary>
    // What arrives through a merge is somebody's word about the day, and a
    // panel holding the old version would bury it with its next save, which
    // carries the day whole. A new row already starts at one, which is past
    // the zero an empty date reads as. A sender repeating itself changes
    // nothing and moves nothing, or a retry would hand a 409 to a panel
    // nobody touched. Only the close job stays out of this.
    private void BumpIfChanged(Day day)
    {
        if (_db.Entry(day).State == EntityState.Added) return;

        bool changed = _db.ChangeTracker.Entries()
            .Any(row => row.State != EntityState.Unchanged && row.Entity switch
            {
                Day same => same == day,
                DayShift placed => placed.DayId == day.Id,
                DaySale sold => sold.DayId == day.Id,
                _ => false,
            });

        if (changed) day.Version++;
    }

    /// <summary>
    /// One more go for a write that met another on the same day. Each write
    /// here lands only on the version it read and only where no row was made
    /// in the meantime, so the one that lost finds out at its save: it lets go
    /// of the day it read, reads the day as it is now and writes again. The
    /// second go meeting yet another write is left to answer for itself.
    /// </summary>
    private async Task<T> OnceMoreAsync<T>(Func<Task<T>> write, Action fresh)
    {
        try
        {
            return await write();
        }
        catch (DbUpdateException error) when (MetAnotherWrite(error))
        {
            ForgetDays();
            fresh();

            return await write();
        }
    }

    /// <summary>Whether a save failed because another write reached the same day first: it moved the version this one read, or made the row, the placement or the line this one was making.</summary>
    private static bool MetAnotherWrite(DbUpdateException error)
        => error is DbUpdateConcurrencyException
            || error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Lets go of every day this context holds, with its placements and sales, so the next read is the database's rather than what a failed save left behind.</summary>
    private void ForgetDays()
    {
        foreach (var entry in _db.ChangeTracker.Entries().ToList())
        {
            // Taken out of the collections that still hold them as well: a
            // template the request read keeps its placements in a list, and
            // a placement left there would be found again by the next save
            // and written a second time.
            switch (entry.Entity)
            {
                case DayShift placed:
                    placed.Shift?.Placements?.Remove(placed);
                    break;

                case Day day:
                    day.User?.CalendarDays?.Remove(day);
                    break;

                case DaySale:
                    break;

                default:
                    continue;
            }

            entry.State = EntityState.Detached;
        }
    }

    /// <summary>A placement as the caller built it, before a failed save gave it a row and a day.</summary>
    private static void Fresh(DayShift placement)
    {
        placement.Id = 0;
        placement.DayId = 0;
        placement.Day = null;
    }

    /// <summary>A sold line as the caller built it, before a failed save gave it a row and a day.</summary>
    private static void Fresh(DaySale line)
    {
        line.Id = 0;
        line.DayId = 0;
        line.Day = null;
    }

    /// <summary>The day with its contents attached, tracked, created if this is the first thing to land on it.</summary>
    private async Task<Day> LoadOrStartDayAsync(int userId, DateOnly date, CancellationToken ct)
    {
        Day? existing = await _db.Days
            .Include(day => day.Shifts)
            .Include(day => day.Sales)
            .FirstOrDefaultAsync(day => day.UserId == userId && day.Date == date, ct);

        if (existing is not null) return existing;

        Day day = new Day { UserId = userId, Date = date, Shifts = [], Sales = [] };

        await _db.Days.AddAsync(day, ct);

        return day;
    }

    /// <summary>How many times a save that named no version is tried against writes landing beside it. Each failed try means another write went in, so this many covers that many devices saving one day at once.</summary>
    private const int LastWordTries = 5;

    public async Task<Day?> UpsertDayAsync(Day incoming, int? seen, CancellationToken ct)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                return await WriteDayAsync(incoming, seen, ct);
            }
            catch (DbUpdateException error) when (MetAnotherWrite(error) && (seen is not null || tried < LastWordTries))
            {
                ForgetDays();

                // Another write landed between the read and this save. Whoever
                // named the version they saw did not see that one: the answer
                // is the conflict the check would have given a moment later.
                if (seen is not null) return null;

                // Whoever named none keeps the last word they always had, over
                // the day as it is now rather than the one read before.
                incoming.Id = 0;
                incoming.Version = 1;
                incoming.User = null;
                (incoming.Shifts ?? []).ForEach(Fresh);
                (incoming.Sales ?? []).ForEach(Fresh);
            }
        }
    }

    private async Task<Day?> WriteDayAsync(Day incoming, int? seen, CancellationToken ct)
    {
        Day? existing = await _db.Days
            .Include(d => d.Shifts)
            .Include(d => d.Sales)
            .FirstOrDefaultAsync(
                d => d.UserId == incoming.UserId && d.Date == incoming.Date,
                ct);

        // Read with the day rather than on its own beforehand, and held to
        // by the save: the row is written only while it still carries the
        // version compared here. No row reads as version zero — the same zero
        // a client sees on an empty day — so creating a day both devices
        // thought empty conflicts only for the second one, which is the truth.
        if (seen is int expected && (existing?.Version ?? 0) != expected) return null;

        if (existing is null)
        {
            incoming.Version = 1;

            await _db.Days.AddAsync(incoming, ct);
            await _db.SaveChangesAsync(ct);

            return incoming;
        }

        existing.Version++;

        // Every scalar the save carries, not a subset. Cash tips, deductions,
        // the tip pool and the fine's reason were each missing here at some
        // point and simply never persisted on a day that already existed: the
        // value came back correct in the response, built from the request, and
        // was gone by the next reload. The copy is derived from the entity now
        // so the next field cannot be forgotten.
        DayScalars.CopyOnto(existing, incoming);

        // A placement that is already on this day keeps the terms it was made
        // under and takes only the save's edits. Replacing it outright — which
        // is what this did — meant the snapshot on DayShift protected nothing:
        // reprice a template in April, open a March day to add a note, and
        // March silently earned more, while the raise vanished from a history
        // that is read out of these very snapshots.
        var (kept, dropped) = DayShiftEdit.Merge(existing.Shifts, incoming.Shifts);

        // Whatever nobody claimed was taken off the day.
        if (dropped.Count > 0) _db.DayShifts.RemoveRange(dropped);

        existing.Shifts = kept;

        // Sales already on the day are corrected where they stand, like the
        // placements above. A save carries the whole day and the autosave
        // sends one for every pause in typing a tip, so deleting and inserting
        // each line again wrote rows for figures that had not moved. Only the
        // count moves: a line keeps the price it was sold at, or fixing a note
        // on an old day would reprice it to today's catalogue.
        List<DaySale> sold = [];

        foreach (DaySale entry in incoming.Sales ?? [])
        {
            DaySale? row = existing.Sales?.FirstOrDefault(sale => sale.SalesId == entry.SalesId);

            if (row is null)
            {
                sold.Add(entry);

                continue;
            }

            row.Quantity = entry.Quantity;

            sold.Add(row);
        }

        List<DaySale> voided = existing.Sales?.Except(sold).ToList() ?? [];

        if (voided.Count > 0) _db.DaySales.RemoveRange(voided);

        existing.Sales = sold;

        await _db.SaveChangesAsync(ct);

        return existing;
    }
}
