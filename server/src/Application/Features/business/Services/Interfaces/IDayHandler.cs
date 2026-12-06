using Shifter.Application.Features.business.DTOs;

namespace Shifter.Application.Features.business.Services.Interfaces;

public interface IDayHandler
{
    /// <summary>The range and its totals.</summary>
    Task<DaysDto> ListAsync(
        int userId, DateOnly from, DateOnly to, CancellationToken ct, string? baseCurrency = null);

    /// <summary>The month a day is in, as <see cref="ListAsync"/> gives it, and what the day page sets beside it, from one read of the days.</summary>
    Task<BriefDaysDto> BriefDaysAsync(int userId, DateOnly day, CancellationToken ct);

    /// <summary>Each month of the range with the totals <see cref="ListAsync"/> gives that month, and the days in brief.</summary>
    Task<MonthlyDto> MonthlyAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>The figures the badges are measured against, over every day there is.</summary>
    Task<BadgeFiguresDto> BadgesAsync(int userId, CancellationToken ct);

    Task<DayDto> SaveAsync(DaySaveDto request, int userId, DateOnly date, CancellationToken ct);
    Task<StruckDayDto[]> BulkAsync(BulkShiftDto request, int userId, CancellationToken ct);

    /// <summary>Colours many days at once, each with its own value.</summary>
    Task<DayDto[]> ColourAsync(BulkColourDto request, int userId, CancellationToken ct);
}
