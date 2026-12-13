using Shifter.Application.Features.Business.DTOs;

namespace Shifter.Application.Features.Business.Services.Interfaces;

public interface IReconciliationHandler
{
    /// <summary>Pay periods touching the range, with what is owed and what came.</summary>
    /// <summary>The pay period containing a date, broken into payslip lines.</summary>
    Task<PayslipCheckDto> CheckAsync(
        int userId, int locationId, DateOnly on, CancellationToken ct, string? stream = null);

    Task<ReconciliationDto> BuildAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct);
}
