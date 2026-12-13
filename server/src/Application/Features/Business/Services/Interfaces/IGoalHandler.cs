using Shifter.Application.Features.Business.DTOs;

namespace Shifter.Application.Features.Business.Services.Interfaces;

public interface IGoalHandler
{
    Task<GoalItemDto[]> ListAsync(int userId, CancellationToken ct);

    /// <summary>Writes the goal for a period and anchor, replacing whatever was there.</summary>
    Task<GoalItemDto> SaveAsync(GoalSaveDto request, int userId, CancellationToken ct);

    Task DeleteAsync(int userId, int id, CancellationToken ct);
}
