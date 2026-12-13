using Shifter.Application.Features.Business.DTOs;

namespace Shifter.Application.Features.Business.Services.Interfaces;

public interface IEventTemplateHandler
{
    Task<EventTemplateDto[]> ListAsync(int userId, bool includeArchived, CancellationToken ct);

    Task<EventTemplateDto> CreateAsync(EventTemplateSaveDto request, int userId, CancellationToken ct);

    Task<EventTemplateDto> UpdateAsync(EventTemplateSaveDto request, int userId, int id, CancellationToken ct);

    Task ArchiveAsync(int userId, int id, bool archived, CancellationToken ct);

    Task DeleteAsync(int userId, int id, CancellationToken ct);
}
