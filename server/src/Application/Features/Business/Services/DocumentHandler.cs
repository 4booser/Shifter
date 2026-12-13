using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Microsoft.EntityFrameworkCore;

namespace Shifter.Application.Features.Business.Services;

/// <summary>The papers without which somebody is not allowed on shift.</summary>
public class DocumentHandler
{
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly UserToday _today;

    public DocumentHandler(ShifterDbContext db, AppClock? clock = null, UserToday? today = null)
    {
        _db = db;
        _clock = clock ?? new AppClock();
        _today = today ?? new UserToday(db, _clock);
    }

    public async Task<DocumentDto[]> ListAsync(int userId, CancellationToken ct)
        => await ListAsync(userId, await _today.OfAsync(userId, ct), ct);

    /// <summary>The documents with the days left counted from a date the caller already has.</summary>
    /// <remarks>For a reminder: the day it goes out is chosen on the clock of the device it goes to, and "one day
    /// left" has to be counted on that same clock. Counted on the newest phone's instead, a browser in another zone
    /// was told on the wrong day or not at all.</remarks>
    public async Task<DocumentDto[]> ListAsync(int userId, DateOnly today, CancellationToken ct)
    {
        WorkDocument[] documents = await _db.Documents
            .AsNoTracking()
            .Where(document => document.UserId == userId)
            .OrderBy(document => document.ExpiresOn)
            .ToArrayAsync(ct);

        return documents.Select(document => ToDto(document, today)).ToArray();
    }

    public async Task<DocumentDto> SaveAsync(
        int userId,
        int? id,
        DocumentSaveDto request,
        CancellationToken ct)
    {
        string name = (request.name ?? string.Empty).Trim();

        if (name.Length is 0 or > WorkDocument.NameMax)
            throw new ValidationException($"A name of 1–{WorkDocument.NameMax} characters, please.", ErrorCodes.FieldLength);

        // A date fifty years out is a typo, and a typo here means the reminder
        // never comes — which is the one failure this feature exists to avoid.
        if (request.expires_on.Year is < 2000 or > 2100)
            throw new ValidationException("That expiry date does not look right.", ErrorCodes.DateFormat);

        WorkDocument document = id is int existing
            ? await _db.Documents.FirstOrDefaultAsync(
                  row => row.Id == existing && row.UserId == userId, ct)
              ?? throw new NotFoundException("That document does not exist.", ErrorCodes.DocumentMissing)
            : new WorkDocument { UserId = userId, Name = name, ExpiresOn = request.expires_on };

        document.Kind = DocumentRules.ParseKind(request.kind);
        document.Name = name;
        document.ExpiresOn = request.expires_on;
        document.Note = DocumentRules.CleanNote(request.note);

        if (id is null) _db.Documents.Add(document);

        await _db.SaveChangesAsync(ct);

        return ToDto(document, await _today.OfAsync(userId, ct));
    }

    public async Task DeleteAsync(int userId, int id, CancellationToken ct)
    {
        WorkDocument document = await _db.Documents
            .FirstOrDefaultAsync(row => row.Id == id && row.UserId == userId, ct)
            ?? throw new NotFoundException("That document does not exist.", ErrorCodes.DocumentMissing);

        _db.Documents.Remove(document);
        await _db.SaveChangesAsync(ct);
    }

    private static DocumentDto ToDto(WorkDocument document, DateOnly today) => new DocumentDto(
        document.Id,
        document.Kind,
        document.Name,
        document.ExpiresOn,
        document.Note,
        document.DaysLeft(today),
        DocumentRules.StateOf(document, today));
}
