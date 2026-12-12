using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

using Xunit;

namespace Shifter.Tests;

/// <summary>In-memory stand-ins for the repositories.</summary>
public sealed class FakeShifterQuery : IShifterQuery
{
    public List<Day> Days { get; } = [];
    public List<Location> Locations { get; } = [];
    public List<Payout> Payouts { get; } = [];
    public List<WorkExpense> Expenses { get; } = [];
    public List<Shift> Shifts { get; } = [];
    public List<Sales> Sales { get; } = [];
    public List<Event> Events { get; } = [];
    public List<Goal> Goals { get; } = [];
    public List<PeriodSettlement> Settlements { get; } = [];

    public Task<PeriodSettlement[]> GetSettlementsAsync(int userId, CancellationToken ct)
        => Task.FromResult(Settlements.Where(entry => entry.UserId == userId).ToArray());

    /// <summary>How many times a range of days has been read.</summary>
    public int DayReads { get; private set; }

    public Task<Day[]> GetDaysInRangeAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        DayReads += 1;

        return Task.FromResult(Days
            .Where(day => day.UserId == userId && day.Date >= from && day.Date <= to)
            .OrderBy(day => day.Date)
            .Select(day => Zone is null ? day : day.InZone(Zone))
            .ToArray());
    }

    /// <summary>The zone every fake person is in; null measures the wall, as before anybody's zone was known.</summary>
    public TimeZoneInfo? Zone { get; set; }

    public Task<TimeZoneInfo> GetZoneAsync(int userId, CancellationToken ct)
        => Task.FromResult(Zone ?? TimeZoneInfo.Utc);

    public Task<Location[]> GetLocationsAsync(int userId, bool includeArchived, CancellationToken ct)
        => Task.FromResult(Locations
            .Where(place => place.UserId == userId && (includeArchived || !place.Archived))
            .ToArray());

    public Task<Location?> GetLocationAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Locations.FirstOrDefault(p => p.UserId == userId && p.Id == id));

    public Task<WorkExpense[]> GetExpensesAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
        => Task.FromResult(Expenses
            .Where(expense => expense.UserId == userId
                && expense.Date >= from && expense.Date <= to)
            .ToArray());

    public Task<WorkExpense?> GetExpenseAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Expenses
            .FirstOrDefault(expense => expense.UserId == userId && expense.Id == id));

    public Task<Payout[]> GetPayoutsAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
        => Task.FromResult(Payouts
            .Where(payout => payout.UserId == userId
                && payout.PeriodTo >= from && payout.PeriodTo <= to)
            .ToArray());

    public Task<Payout[]> GetPayoutsReceivedAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
        => Task.FromResult(Payouts
            .Where(payout => payout.UserId == userId
                && payout.ReceivedOn >= from && payout.ReceivedOn <= to)
            .ToArray());

    public Task<Payout?> GetPayoutAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Payouts.FirstOrDefault(p => p.UserId == userId && p.Id == id));

    public Task<Shift[]> GetShiftsByIdsAsync(int userId, int[] ids, CancellationToken ct)
        => Task.FromResult(Shifts
            .Where(shift => shift.UserId == userId && ids.Contains(shift.Id))
            .ToArray());

    public Task<Shift[]> GetShiftsAsync(int userId, bool includeArchived, CancellationToken ct)
        => Task.FromResult(Shifts
            .Where(shift => shift.UserId == userId && (includeArchived || !shift.Archived))
            .ToArray());

    public Task<Shift?> GetShiftAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Shifts.FirstOrDefault(s => s.UserId == userId && s.Id == id));

    public Task<Sales[]> GetSalesAsync(int userId, bool includeArchived, CancellationToken ct)
        => Task.FromResult(Sales
            .Where(item => item.UserId == userId && (includeArchived || !item.Archived))
            .ToArray());

    public Task<Sales?> GetSalesItemAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Sales.FirstOrDefault(s => s.UserId == userId && s.Id == id));

    public Task<Sales[]> GetSalesByIdsAsync(int userId, int[] ids, CancellationToken ct)
        => Task.FromResult(Sales
            .Where(item => item.UserId == userId && ids.Contains(item.Id))
            .ToArray());

    // Overlap rather than containment, exactly as the real query does: a test
    // that only saw events starting inside the range would pass against a
    // repository that quietly drops the ones running through it.
    public Task<Goal[]> GetGoalsAsync(int userId, CancellationToken ct)
        => Task.FromResult(Goals.Where(item => item.UserId == userId).ToArray());

    public Task<Goal?> GetGoalAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Goals.FirstOrDefault(item => item.UserId == userId && item.Id == id));

    public Task<Goal?> FindGoalAsync(
        int userId,
        GoalPeriod period,
        DateOnly? anchor,
        CancellationToken ct)
        => Task.FromResult(Goals.FirstOrDefault(
            item => item.UserId == userId && item.Period == period && item.Anchor == anchor));

    public List<ExpenseRule> ExpenseRules { get; } = [];

    public Task<ExpenseRule[]> GetExpenseRulesAsync(int userId, CancellationToken ct)
        => Task.FromResult(ExpenseRules.Where(rule => rule.UserId == userId).ToArray());

    public Task<ExpenseRule?> GetExpenseRuleAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(ExpenseRules.FirstOrDefault(rule => rule.Id == id && rule.UserId == userId));

    public List<EventTemplate> EventTemplates { get; } = [];

    public Task<EventTemplate[]> GetEventTemplatesAsync(int userId, bool includeArchived, CancellationToken ct)
        => Task.FromResult(EventTemplates
            .Where(item => item.UserId == userId && (includeArchived || !item.Archived))
            .OrderBy(item => item.Name)
            .ToArray());

    public Task<EventTemplate?> GetEventTemplateAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(EventTemplates.FirstOrDefault(item => item.Id == id && item.UserId == userId));

    public Task<Event[]> GetEventsInRangeAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
        => Task.FromResult(Events
            .Where(item => item.UserId == userId
                && item.StartDate <= to
                && item.EndDate >= from)
            .OrderBy(item => item.StartDate)
            .ToArray());

    public Task<Event?> GetEventAsync(int userId, int id, CancellationToken ct)
        => Task.FromResult(Events.FirstOrDefault(item => item.UserId == userId && item.Id == id));
}

public sealed class FakeShifterCommand : IShifterCommand
{
    /// <summary>The query side, when a test has one.</summary>
    private readonly FakeShifterQuery? _query;

    public FakeShifterCommand(FakeShifterQuery? query = null) => _query = query;

    public List<Day> Saved { get; } = [];
    public List<Event> Events { get; } = [];
    public List<Goal> Goals { get; } = [];
    public int SalesUsage { get; set; }
    public int ShiftsAtLocation { get; set; }
    public List<object> Deleted { get; } = [];

    public Task<Day?> UpsertDayAsync(Day incoming, int? seen, CancellationToken ct)
    {
        int current = _query?.Days
            .Where(day => day.UserId == incoming.UserId && day.Date == incoming.Date)
            .Select(day => day.Version)
            .FirstOrDefault() ?? 0;

        if (seen is int expected && current != expected) return Task.FromResult<Day?>(null);

        Saved.Add(incoming);

        return Task.FromResult<Day?>(incoming);
    }

    /// <summary>Dates handed to the bulk colour call, in the order they came.</summary>
    public List<KeyValuePair<DateOnly, string?>> Coloured { get; } = [];

    public Task<Day[]> ApplyColourAsync(
        int userId,
        Dictionary<DateOnly, string?> colours,
        CancellationToken ct)
    {
        Coloured.AddRange(colours);

        Day[] touched = colours
            .Where(pair => pair.Value is not null)
            .Select(pair => new Day
            {
                UserId = userId,
                Date = pair.Key,
                Colour = pair.Value,
            })
            .ToArray();

        Saved.AddRange(touched);

        return Task.FromResult(touched);
    }

    public Task<StruckDay[]> ApplyShiftAsync(
        int userId,
        DateOnly[] dates,
        Shift shift,
        bool add,
        DateTime utcNow,
        TimeZoneInfo zone,
        CancellationToken ct)
    {
        Day[] touched = dates
            .Select(date => new Day
            {
                UserId = userId,
                Date = date,
                // The same rule the real one follows.
                Shifts = add ? [DayShift.Painted(shift, date, utcNow, zone)] : [],
            })
            .ToArray();

        Saved.AddRange(touched);

        // Every date here starts empty: putting a shift on changes it, and there is nothing to take off.
        return Task.FromResult(touched.Select(day => new StruckDay(day, add)).ToArray());
    }

    public Task RetimePlannedAsync(Shift before, Shift after, DateOnly today, CancellationToken ct)
    {
        foreach (Day day in _query?.Days ?? [])
        {
            foreach (DayShift entry in (day.Shifts ?? []).Where(row => row.ShiftId == after.Id))
            {
                if (DayShiftEdit.FollowHours(entry, day.Date, today, before, after))
                    day.Version++;
            }
        }

        return Task.CompletedTask;
    }

    public Task<int> CountSalesUsageAsync(int salesId, CancellationToken ct)
        => Task.FromResult(SalesUsage);

    public Task<int> CountShiftsAtLocationAsync(int locationId, CancellationToken ct)
        => Task.FromResult(ShiftsAtLocation);

    public Task DeleteLocationAsync(Location location, CancellationToken ct)
    {
        Deleted.Add(location);

        return Task.CompletedTask;
    }

    /// <summary>Records which place was cleared off its templates, if any.</summary>
    public int? DetachedFrom { get; private set; }

    public Task DetachShiftsFromLocationAsync(int locationId, CancellationToken ct)
    {
        DetachedFrom = locationId;

        return Task.CompletedTask;
    }

    public Task DeleteSalesAsync(Sales sales, CancellationToken ct)
    {
        Deleted.Add(sales);

        return Task.CompletedTask;
    }

    /// <summary>Who asked for the clean slate; the real sweep is covered over HTTP.</summary>
    public int? WipedFor { get; private set; }

    public Task<int> WipePayoutsAsync(int userId, CancellationToken ct)
    {
        WipedFor = userId;

        return Task.FromResult(0);
    }

    public List<GoalCheer> Cheers { get; } = [];

    public Task AddGoalCheerAsync(GoalCheer cheer, CancellationToken ct)
    {
        Cheers.Add(cheer);

        return Task.CompletedTask;
    }

    public Task DeletePayoutAsync(Payout payout, CancellationToken ct)
    {
        Deleted.Add(payout);

        return Task.CompletedTask;
    }

    public Task<bool> AddDayAsync(Day day, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> AddShiftAsync(Shift shift, CancellationToken ct)
    {
        if (_query is not null)
        {
            shift.Id = shift.Id == 0 ? _query.Shifts.Count + 1 : shift.Id;

            // Attaching the place is what EF's Include does on the re-read.
            shift.Location = _query.Locations
                .FirstOrDefault(place => place.Id == shift.LocationId);

            _query.Shifts.Add(shift);
        }

        return Task.FromResult(true);
    }
    public Task<bool> AddSalesAsync(Sales sales, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> AddLocationAsync(Location location, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> AddPayoutAsync(Payout payout, CancellationToken ct) => Task.FromResult(true);

    public Task<bool> AddExpenseAsync(WorkExpense expense, CancellationToken ct) => Task.FromResult(true);

    public Task DeleteExpenseAsync(WorkExpense expense, CancellationToken ct) => Task.CompletedTask;

    public Task<bool> AddGoalAsync(Goal item, CancellationToken ct)
    {
        Goals.Add(item);
        _query?.Goals.Add(item);

        return Task.FromResult(true);
    }

    /// <summary>The row is already the tracked instance, so this only records
    /// that a save happened.</summary>
    public Task UpdateGoalAsync(Goal item, CancellationToken ct)
    {
        if (!Goals.Contains(item)) Goals.Add(item);

        return Task.CompletedTask;
    }

    public Task DeleteGoalAsync(Goal item, CancellationToken ct)
    {
        Goals.Remove(item);
        _query?.Goals.Remove(item);
        Deleted.Add(item);

        return Task.CompletedTask;
    }

    /// <summary>The query's list when there is one — a write has to be readable.</summary>
    public List<EventTemplate> EventTemplates => _query?.EventTemplates ?? _ownTemplates;

    private readonly List<EventTemplate> _ownTemplates = [];

    public List<ExpenseRule> ExpenseRules => _query?.ExpenseRules ?? _ownRules;

    private readonly List<ExpenseRule> _ownRules = [];

    public Task<bool> AddExpenseRuleAsync(ExpenseRule rule, CancellationToken ct)
    {
        if (rule.Id == 0) rule.Id = ExpenseRules.Count + 1;

        ExpenseRules.Add(rule);

        return Task.FromResult(true);
    }

    public Task DeleteExpenseRuleAsync(ExpenseRule rule, CancellationToken ct)
    {
        foreach (var row in _query?.Expenses ?? []) if (row.RuleId == rule.Id) row.RuleId = null;

        ExpenseRules.Remove(rule);

        return Task.CompletedTask;
    }

    public Task<bool> AddEventTemplateAsync(EventTemplate item, CancellationToken ct)
    {
        if (item.Id == 0) item.Id = EventTemplates.Count + 1;

        EventTemplates.Add(item);

        return Task.FromResult(true);
    }

    public Task DeleteEventTemplateAsync(EventTemplate item, CancellationToken ct)
    {
        foreach (var row in Events.Where(row => row.TemplateId == item.Id)) row.TemplateId = null;

        EventTemplates.Remove(item);

        return Task.CompletedTask;
    }

    public Task<Event> AddEventAsync(Event item, CancellationToken ct)
    {
        Event? made = item.ClientId is null
            ? null
            : Events.FirstOrDefault(row => row.UserId == item.UserId && row.ClientId == item.ClientId);

        if (made is not null) return Task.FromResult(made);

        Events.Add(item);

        return Task.FromResult(item);
    }

    public Task DeleteEventAsync(Event item, CancellationToken ct)
    {
        Events.Remove(item);
        Deleted.Add(item);

        return Task.CompletedTask;
    }

    public Task SettlePeriodAsync(
        int userId, int locationId, DateOnly periodFrom, string stream,
        string? kind, string? note, CancellationToken ct)
    {
        List<PeriodSettlement> rows = _query?.Settlements ?? [];

        rows.RemoveAll(entry =>
            entry.UserId == userId
            && entry.LocationId == locationId
            && entry.PeriodFrom == periodFrom
            && entry.Stream == stream);

        if (kind is not null)
        {
            rows.Add(new PeriodSettlement
            {
                UserId = userId,
                LocationId = locationId,
                PeriodFrom = periodFrom,
                Stream = stream,
                Kind = kind,
                Note = note,
            });
        }

        return Task.CompletedTask;
    }

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Every merge a delivery asked for, in order.</summary>
    public List<DaySalesMerge> Merges { get; } = [];

    /// <summary>Placements written by an hours delivery, with their date.</summary>
    public List<(DateOnly Date, DayShift Placement)> Placed { get; } = [];

    public Task<Day> MergeDaySalesAsync(int userId, DaySalesMerge incoming, CancellationToken ct)
    {
        Merges.Add(incoming);

        Day day = Existing(userId, incoming.Date);

        if (incoming.Tips is not null) day.Tips = incoming.Tips;
        if (incoming.TipsCash is not null) day.TipsCash = incoming.TipsCash;
        if (incoming.Deductions is not null) day.Deductions = incoming.Deductions;
        if (incoming.Note is not null) day.Note = incoming.Note;

        day.Sales ??= [];

        foreach (DaySale entry in incoming.Sales)
        {
            day.Sales.RemoveAll(row => row.SalesId == entry.SalesId);

            if (entry.Quantity > 0) day.Sales.Add(entry);
        }

        if (incoming.Replace)
        {
            int[] sent = incoming.Sales.Select(entry => entry.SalesId).ToArray();

            day.Sales.RemoveAll(row => !sent.Contains(row.SalesId));
        }

        Saved.Add(day);

        return Task.FromResult(day);
    }

    public Task<Day> MergeDayShiftAsync(
        int userId,
        DateOnly date,
        DayShift placement,
        MergeTerms terms,
        CancellationToken ct)
    {
        Placed.Add((date, placement));

        Day day = Existing(userId, date);

        day.Shifts ??= [];
        day.Shifts.RemoveAll(entry => entry.ShiftId == placement.ShiftId);
        day.Shifts.Add(placement);

        Saved.Add(day);

        return Task.FromResult(day);
    }

    /// <summary>The day already on the calendar, or a new one.</summary>
    private Day Existing(int userId, DateOnly date)
    {
        Day? day = _query?.Days.FirstOrDefault(item => item.UserId == userId && item.Date == date);

        if (day is not null) return day;

        day = new Day { UserId = userId, Date = date, Shifts = [], Sales = [] };

        _query?.Days.Add(day);

        return day;
    }
}

/// <summary>A clock stopped at the moment a test needs.</summary>
public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Builders that keep the arrange blocks down to what a test is about.</summary>
public static class Build
{
    public const int UserId = 1;

    public static Location Place(
        int id,
        string name = "Bar",
        decimal tipOutOfTips = 0m,
        decimal tipOutOfSales = 0m,
        decimal meal = 0m,
        double overtimeAfter = 40,
        decimal multiplier = 1.5m) => new Location
        {
            Id = id,
            UserId = UserId,
            Name = name,
            TipOutOfTipsPercent = tipOutOfTips,
            TipOutOfSalesPercent = tipOutOfSales,
            MealDeduction = meal,
            OvertimeWeeklyHours = overtimeAfter,
            OvertimeMultiplier = multiplier,
        };

    public static Shift Template(
        int id,
        int? locationId = null,
        Location? location = null,
        string name = "Day",
        SalaryPeriod period = SalaryPeriod.Hour,
        decimal amount = 100m,
        string start = "09:00",
        string end = "17:00") => new Shift
        {
            Id = id,
            UserId = UserId,
            Name = name,
            LocationId = locationId ?? location?.Id,
            Location = location,
            SalaryPeriod = period,
            SalaryAmount = amount,
            StartTime = TimeOnly.Parse(start),
            EndTime = TimeOnly.Parse(end),
        };

    public static Day WorkedDay(
        string date,
        Shift template,
        bool worked = true,
        decimal? tips = null,
        decimal? deductions = null,
        List<DaySale>? sales = null) => new Day
        {
            UserId = UserId,
            Date = DateOnly.Parse(date),
            Shifts = [DayShift.From(template, worked)],
            Sales = sales,
            Tips = tips,
            Deductions = deductions,
        };

    public static DaySale Sale(int id, int quantity, decimal price, decimal percentage) =>
        new DaySale
        {
            SalesId = id,
            Sales = new Sales { Id = id, UserId = UserId, Name = "Wine", Price = price },
            Quantity = quantity,
            UnitPrice = price,
            Percentage = percentage,
        };
}
