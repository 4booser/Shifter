using Shifter.Application.Features.business.DTOs;

namespace Shifter.Application.Features.business.Services.Interfaces;

public interface IDayHandler
{
    /// <summary>The range and its totals.</summary>
    Task<DaysDto> ListAsync(
        int userId, DateOnly from, DateOnly to, CancellationToken ct, string? baseCurrency = null);
    Task<DayDto> SaveAsync(DaySaveDto request, int userId, DateOnly date, CancellationToken ct);
    Task<StruckDayDto[]> BulkAsync(BulkShiftDto request, int userId, CancellationToken ct);

    /// <summary>Colours many days at once, each with its own value.</summary>
    Task<DayDto[]> ColourAsync(BulkColourDto request, int userId, CancellationToken ct);
}
