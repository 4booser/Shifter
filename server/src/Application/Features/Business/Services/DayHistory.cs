using Microsoft.EntityFrameworkCore;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Business.Services;

/// <summary>One write that touched a day, as it left the day.</summary>
public sealed record DayHistoryEntryDto(
    DateTime at,
    string source,
    int shift_count,
    int worked_count,
    double hours,
    decimal earned,
    decimal tips,
    int sales_units);

public sealed record DayHistoryDto(DayHistoryEntryDto[] entries);

/// <summary>A day's history: every write that touched it, newest first. Rows the audit writer left, read as they are.</summary>
public sealed class DayHistory
{
    private readonly ShifterDbContext _db;

    public DayHistory(ShifterDbContext db) => _db = db;

    public async Task<DayHistoryDto> OfAsync(int userId, DateOnly day, CancellationToken ct)
        => new(await _db.DayAudits
            .AsNoTracking()
            .Where(audit => audit.UserId == userId && audit.Date == day)
            .OrderByDescending(audit => audit.At)
            .Take(50)
            .Select(audit => new DayHistoryEntryDto(
                audit.At,
                audit.Source,
                audit.ShiftCount,
                audit.WorkedCount,
                audit.Hours,
                audit.Earned,
                audit.Tips,
                audit.SalesUnits))
            .ToArrayAsync(ct));
}
