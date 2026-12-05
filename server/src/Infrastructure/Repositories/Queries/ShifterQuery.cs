using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Infrastructure.Repositories.Queries;

public class ShifterQuery : IShifterQuery
{
    public async Task<int?> GetDayVersionAsync(int userId, DateOnly date, CancellationToken ct)
        => await _db.Days.AsNoTracking()
            .Where(day => day.UserId == userId && day.Date == date)
            .Select(day => (int?)day.Version)
            .FirstOrDefaultAsync(ct);

    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;

    /// <summary>Each person's zone, read once per request however many ranges it reads.</summary>
    private readonly Dictionary<int, TimeZoneInfo> _zones = [];

    public ShifterQuery(ShifterDbContext db, AppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<TimeZoneInfo> GetZoneAsync(int userId, CancellationToken ct)
    {
        if (_zones.TryGetValue(userId, out TimeZoneInfo? known)) return known;

        TimeZoneInfo zone = await UserZones.OfAsync(_db, _clock, userId, ct);

        _zones[userId] = zone;

        return zone;
    }

    /// <summary>One round trip for a whole set of ids, scoped to the owner and to live templates.</summary>
    public async Task<Shift[]> GetShiftsByIdsAsync(int userId, int[] ids, CancellationToken ct)
    {
        return await _db.Shifts
            .Include(s => s.Location)
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && !s.Archived && ids.Contains(s.Id))
            .ToArrayAsync(ct);
    }

    public async Task<Shift[]> GetShiftsAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
    {
        return await _db.Shifts
            .AsNoTracking()
            .Include(s => s.Location)
            .Include(s => s.Breaks)
            .Where(s => s.UserId == userId && (includeArchived || !s.Archived))
            .OrderBy(s => s.Archived)
            .ThenBy(s => s.Name)
            .ToArrayAsync(ct);
    }

    public async Task<Sales[]> GetSalesAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
    {
        return await _db.Sales
            .AsNoTracking()
            .Where(s => s.UserId == userId && (includeArchived || !s.Archived))
            .OrderBy(s => s.Archived)
            .ThenBy(s => s.Name)
            .ToArrayAsync(ct);
    }

    // Tracked: the caller mutates and saves these.
    public async Task<Shift?> GetShiftAsync(int userId, int id, CancellationToken ct)
    {
        return await _db.Shifts
            .Include(s => s.Location)
            .Include(s => s.Breaks)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Id == id, ct);
    }

    public async Task<Sales?> GetSalesItemAsync(int userId, int id, CancellationToken ct)
    {
        return await _db.Sales
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Id == id, ct);
    }

    public async Task<Sales[]> GetSalesByIdsAsync(int userId, int[] ids, CancellationToken ct)
    {
        return await _db.Sales
            .Where(s => s.UserId == userId && !s.Archived && ids.Contains(s.Id))
            .ToArrayAsync(ct);
    }

    /// <summary>A month of the calendar in one query.</summary>
    public async Task<Day[]> GetDaysInRangeAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        Day[] days = await _db.Days
            .AsNoTracking()
            .Include(d => d.Shifts)!
                .ThenInclude(entry => entry.Shift)!
                .ThenInclude(shift => shift!.Location)
            .Include(d => d.Sales)!
                .ThenInclude(entry => entry.Sales)
            .Where(d => d.UserId == userId && d.Date >= from && d.Date <= to)
            .OrderBy(d => d.Date)
            .ToArrayAsync(ct);

        // Every reader of a range is pricing or counting hours, and the hours
        // are real ones: on the night the clocks change a shift lasts what it
        // lasted where its owner is, not what the wall says.
        if (days.Any(day => day.Shifts is { Count: > 0 }))
        {
            TimeZoneInfo zone = await GetZoneAsync(userId, ct);

            foreach (Day day in days) day.InZone(zone);
        }

        return days;
    }

    public async Task<Goal[]> GetGoalsAsync(int userId, CancellationToken ct)
        => await _db.Goals
            .AsNoTracking()
            .Where(item => item.UserId == userId)
            .OrderBy(item => item.Period)
            .ThenBy(item => item.Anchor)
            .ToArrayAsync(ct);

    public async Task<Goal?> GetGoalAsync(int userId, int id, CancellationToken ct)
        => await _db.Goals
            .FirstOrDefaultAsync(item => item.UserId == userId && item.Id == id, ct);

    public async Task<Goal?> FindGoalAsync(
        int userId,
        GoalPeriod period,
        DateOnly? anchor,
        CancellationToken ct)
    {
        // Tracked, not no-tracking: the caller updates the row it gets back
        // rather than inserting a second rule for the same period.
        return await _db.Goals.FirstOrDefaultAsync(
            item => item.UserId == userId && item.Period == period && item.Anchor == anchor,
            ct);
    }

    public async Task<ExpenseRule[]> GetExpenseRulesAsync(int userId, CancellationToken ct)
        => await _db.ExpenseRules
            .Include(rule => rule.Location)
            .AsNoTracking()
            .Where(rule => rule.UserId == userId)
            .OrderBy(rule => rule.Note)
            .ToArrayAsync(ct);

    public async Task<ExpenseRule?> GetExpenseRuleAsync(int userId, int id, CancellationToken ct)
        => await _db.ExpenseRules
            .Include(rule => rule.Location)
            .FirstOrDefaultAsync(rule => rule.Id == id && rule.UserId == userId, ct);

    public async Task<EventTemplate[]> GetEventTemplatesAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
        => await _db.EventTemplates
            .AsNoTracking()
            .Where(item => item.UserId == userId && (includeArchived || !item.Archived))
            .OrderBy(item => item.Name)
            .ToArrayAsync(ct);

    public async Task<EventTemplate?> GetEventTemplateAsync(int userId, int id, CancellationToken ct)
        => await _db.EventTemplates
            .FirstOrDefaultAsync(item => item.Id == id && item.UserId == userId, ct);

    public async Task<Event[]> GetEventsInRangeAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        // Overlap, not containment: a fortnight of leave that starts in the
        // previous month still belongs on this month's calendar.
        return await _db.Events
            .AsNoTracking()
            .Where(item => item.UserId == userId
                && item.StartDate <= to
                // One-offs overlap by their range; a repeating rule is alive
                // for the whole stretch until its until-date, whatever its
                // anchor's EndDate says.
                && (item.EndDate >= from
                    || (item.RepeatWeekdays != null
                        && (item.RepeatUntil == null || item.RepeatUntil >= from))))
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.Id)
            .ToArrayAsync(ct);
    }

    public async Task<Event?> GetEventAsync(int userId, int id, CancellationToken ct)
    {
        return await _db.Events
            .FirstOrDefaultAsync(item => item.UserId == userId && item.Id == id, ct);
    }

    public async Task<Location[]> GetLocationsAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
    {
        return await _db.Locations
            .AsNoTracking()
            .Where(l => l.UserId == userId && (includeArchived || !l.Archived))
            .OrderBy(l => l.Archived)
            .ThenBy(l => l.Name)
            .ToArrayAsync(ct);
    }

    public async Task<Location?> GetLocationAsync(int userId, int id, CancellationToken ct)
    {
        return await _db.Locations
            .FirstOrDefaultAsync(l => l.UserId == userId && l.Id == id, ct);
    }

    /// <summary>Payments whose period ends inside the range.</summary>
    public async Task<WorkExpense[]> GetExpensesAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
        => await _db.Expenses
            .Include(expense => expense.Location)
            .AsNoTracking()
            .Where(expense => expense.UserId == userId
                && expense.Date >= from
                && expense.Date <= to)
            .OrderByDescending(expense => expense.Date)
            .ToArrayAsync(ct);

    public async Task<WorkExpense?> GetExpenseAsync(int userId, int id, CancellationToken ct)
        => await _db.Expenses
            .Include(expense => expense.Location)
            .FirstOrDefaultAsync(expense => expense.UserId == userId && expense.Id == id, ct);

    public async Task<Payout[]> GetPayoutsAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        return await _db.Payouts
            .Include(payout => payout.Location)
            .AsNoTracking()
            .Where(p => p.UserId == userId && p.PeriodTo >= from && p.PeriodTo <= to)
            .OrderByDescending(p => p.ReceivedOn)
            .ToArrayAsync(ct);
    }

    public async Task<Payout?> GetPayoutAsync(int userId, int id, CancellationToken ct)
    {
        return await _db.Payouts
            .Include(payout => payout.Location)
            .FirstOrDefaultAsync(p => p.UserId == userId && p.Id == id, ct);
    }

    public async Task<PeriodSettlement[]> GetSettlementsAsync(int userId, CancellationToken ct)
    {
        // Every one of them, not a window: a line drawn under an old period
        // has to keep holding when somebody scrolls back to that month.
        return await _db.PeriodSettlements
            .AsNoTracking()
            .Where(entry => entry.UserId == userId)
            .ToArrayAsync(ct);
    }
}
