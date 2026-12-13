using Shifter.Domain.Entities;

namespace Shifter.Application.Common.Repositories;

public interface IShifterQuery
{
    Task<Shift[]> GetShiftsByIdsAsync(int userId, int[] ids, CancellationToken ct);

    /// <summary>Palette contents. Archived templates are included only on request.</summary>
    Task<Shift[]> GetShiftsAsync(int userId, bool includeArchived, CancellationToken ct);
    Task<Sales[]> GetSalesAsync(int userId, bool includeArchived, CancellationToken ct);

    /// <summary>Owner-scoped single fetch for editing.</summary>
    Task<Shift?> GetShiftAsync(int userId, int id, CancellationToken ct);
    Task<Sales?> GetSalesItemAsync(int userId, int id, CancellationToken ct);

    Task<Sales[]> GetSalesByIdsAsync(int userId, int[] ids, CancellationToken ct);
    /// <summary>The days of a range, each shift measured on its date in its owner's zone.</summary>
    Task<Day[]> GetDaysInRangeAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>The zone a person's shifts are measured in.</summary>
    Task<TimeZoneInfo> GetZoneAsync(int userId, CancellationToken ct);

    Task<Location[]> GetLocationsAsync(int userId, bool includeArchived, CancellationToken ct);
    Task<Location?> GetLocationAsync(int userId, int id, CancellationToken ct);

    Task<Payout[]> GetPayoutsAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);
    Task<Payout?> GetPayoutAsync(int userId, int id, CancellationToken ct);

    /// <summary>Payments that arrived inside the range, whatever period they were for.</summary>
    Task<Payout[]> GetPayoutsReceivedAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);
    Task<WorkExpense[]> GetExpensesAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);
    Task<WorkExpense?> GetExpenseAsync(int userId, int id, CancellationToken ct);

    /// <summary>Shortfalls this person has drawn a line under.</summary>
    Task<PeriodSettlement[]> GetSettlementsAsync(int userId, CancellationToken ct);

    /// <summary>Everything overlapping the range, not only what starts inside it.</summary>
    Task<Event[]> GetEventsInRangeAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>The event palette: what somebody puts on days that is not work.</summary>
    Task<EventTemplate[]> GetEventTemplatesAsync(int userId, bool includeArchived, CancellationToken ct);

    /// <summary>Costs that come round: a travel pass, a locker, a whip-round.</summary>
    Task<ExpenseRule[]> GetExpenseRulesAsync(int userId, CancellationToken ct);
    Task<ExpenseRule?> GetExpenseRuleAsync(int userId, int id, CancellationToken ct);
    Task<EventTemplate?> GetEventTemplateAsync(int userId, int id, CancellationToken ct);
    Task<Event?> GetEventAsync(int userId, int id, CancellationToken ct);

    Task<Goal[]> GetGoalsAsync(int userId, CancellationToken ct);
    Task<Goal?> GetGoalAsync(int userId, int id, CancellationToken ct);
    /// <summary>The row a period+anchor pair already occupies, if any.</summary>
    Task<Goal?> FindGoalAsync(int userId, GoalPeriod period, DateOnly? anchor, CancellationToken ct);
}
