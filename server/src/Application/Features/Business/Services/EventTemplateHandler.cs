using System.Globalization;
using System.Text.RegularExpressions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Business.Services;

/// <summary>The palette for everything on the calendar that is not a shift.</summary>
public partial class EventTemplateHandler : IEventTemplateHandler
{
    private readonly IShifterCommand _command;
    private readonly IShifterQuery _query;

    public EventTemplateHandler(IShifterCommand command, IShifterQuery query)
    {
        _command = command;
        _query = query;
    }

    public async Task<EventTemplateDto[]> ListAsync(int userId, bool includeArchived, CancellationToken ct)
        => (await _query.GetEventTemplatesAsync(userId, includeArchived, ct)).Select(ToDto).ToArray();

    public async Task<EventTemplateDto> CreateAsync(EventTemplateSaveDto request, int userId, CancellationToken ct)
    {
        var item = new EventTemplate
        {
            UserId = userId,
            Name = string.Empty,
            Colour = "#000000",
        };

        Apply(request, item);

        await _command.AddEventTemplateAsync(item, ct);

        return ToDto(item);
    }

    public async Task<EventTemplateDto> UpdateAsync(
        EventTemplateSaveDto request, int userId, int id, CancellationToken ct)
    {
        var item = await _query.GetEventTemplateAsync(userId, id, ct)
            ?? throw new NotFoundException("Event template does not exist.", ErrorCodes.EventTemplateMissing);

        Apply(request, item);

        await _command.SaveAsync(ct);

        return ToDto(item);
    }

    /// <summary>Archiving, not deleting: the events already on the calendar carry their own copy of everything, so the row…</summary>
    public async Task ArchiveAsync(int userId, int id, bool archived, CancellationToken ct)
    {
        var item = await _query.GetEventTemplateAsync(userId, id, ct)
            ?? throw new NotFoundException("Event template does not exist.", ErrorCodes.EventTemplateMissing);

        item.Archived = archived;

        await _command.SaveAsync(ct);
    }

    public async Task DeleteAsync(int userId, int id, CancellationToken ct)
    {
        var item = await _query.GetEventTemplateAsync(userId, id, ct)
            ?? throw new NotFoundException("Event template does not exist.", ErrorCodes.EventTemplateMissing);

        await _command.DeleteEventTemplateAsync(item, ct);
    }

    private static void Apply(EventTemplateSaveDto request, EventTemplate item)
    {
        var name = request.name?.Trim() ?? string.Empty;

        if (name.Length == 0)
            throw new ValidationException("Event template needs a name.", ErrorCodes.FieldRequired);

        if (name.Length > EventTemplate.NameMax)
            throw new ValidationException($"Name must be at most {EventTemplate.NameMax} characters.", ErrorCodes.FieldTooLong);

        if (!HexColour().IsMatch(request.colour ?? string.Empty))
            throw new ValidationException("Colour must be a hex value like #1F3A5F.", ErrorCodes.ColourFormat);

        var start = ParseTime(request.start_time, "start");
        var end = ParseTime(request.end_time, "end");

        // An end without a start says nothing about when anything happens.
        if (start is null && end is not null)
            throw new ValidationException("An end time needs a start time.", ErrorCodes.TimeStartMissing);

        if (request.cost is decimal cost && cost < 0)
            throw new ValidationException("An event cannot cost a negative amount.", ErrorCodes.MoneyNegative);

        item.Name = name;
        item.Symbol = string.IsNullOrWhiteSpace(request.symbol) ? null : request.symbol.Trim();
        item.Colour = request.colour!.ToUpperInvariant();
        item.Kind = ParseKind(request.kind);
        item.StartTime = start;
        item.EndTime = end;
        item.Cost = request.cost;
    }

    private static TimeOnly? ParseTime(string? value, string which)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (!TimeOnly.TryParseExact(
                value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw new ValidationException($"Event {which} time must look like 09:00.", ErrorCodes.TimeFormat);
        }

        return parsed;
    }

    private static EventKind ParseKind(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "vacation" => EventKind.Vacation,
        "sick" => EventKind.Sick,
        "dayoff" => EventKind.DayOff,
        null or "" or "ordinary" => EventKind.Ordinary,
        _ => throw new ValidationException("kind must be ordinary, vacation, sick or dayoff.", ErrorCodes.FieldChoice),
    };

    /// <summary>Hours the palette can print beside the name, the way a shift shows its span.</summary>
    private static double Hours(TimeOnly? start, TimeOnly? end)
    {
        if (start is null || end is null) return 0;

        var span = (end.Value - start.Value).TotalHours;

        return span <= 0 ? span + 24 : span;
    }

    private static EventTemplateDto ToDto(EventTemplate item) => new(
        item.Id,
        item.Name,
        item.Symbol,
        item.Colour,
        EventHandler.KindName(item.Kind),
        item.StartTime?.ToString("HH:mm"),
        item.EndTime?.ToString("HH:mm"),
        item.Cost,
        item.Archived,
        Math.Round(Hours(item.StartTime, item.EndTime), 2));

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();
}
