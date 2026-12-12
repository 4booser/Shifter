using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Brief;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Account.Services;

/// <summary>Both consents as an account has them.</summary>
public readonly record struct Consents(bool ModelWording, bool PhotoReading);

/// <summary>
/// What an account has agreed may leave for an outside service: the month's
/// figures and the questions asked, to the model that words the brief and the
/// assistant, and a photographed rota or receipt, to the service that reads
/// it. Each is off until its owner switches it on, and each can be taken back.
/// </summary>
public sealed class ConsentsService
{
    private readonly ShifterDbContext _db;

    public ConsentsService(ShifterDbContext db) => _db = db;

    public async Task<Consents> GetAsync(int userId, CancellationToken ct)
    {
        var consents = await _db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new { user.ModelWording, user.PhotoReading })
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        return new Consents(consents.ModelWording, consents.PhotoReading);
    }

    /// <summary>Gives a consent or takes it back. One left as null stays as it is.</summary>
    public async Task<Consents> SetAsync(int userId, bool? modelWording, bool? photoReading, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(row => row.Id == userId, ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        var wordingChanged = modelWording is bool wording && wording != user.ModelWording;

        if (modelWording is bool wanted) user.ModelWording = wanted;
        if (photoReading is bool photo) user.PhotoReading = photo;

        await _db.SaveChangesAsync(ct);

        // The briefs kept for the day were written under the other answer.
        // Taken back, the model's words go, so they are not kept here any
        // longer than they are shown; given, the day's brief is free to be
        // written again and does not wait for the month's total to move.
        if (wordingChanged)
        {
            await _db.DailyBriefs
                .Where(brief => brief.UserId == userId
                    && (user.ModelWording || brief.Source == BriefService.ModelSource))
                .ExecuteDeleteAsync(ct);
        }

        return new Consents(user.ModelWording, user.PhotoReading);
    }

    /// <summary>
    /// A photo is read by an outside service, so it is read only for an account
    /// that has agreed to that. Refused before the service is called, with a
    /// code the client answers by asking, in the very action that needed the
    /// answer.
    /// </summary>
    public async Task RequirePhotoReadingAsync(int userId, CancellationToken ct)
    {
        if (await OutsideConsent.PhotoReadingAsync(_db, userId, ct)) return;

        throw new ConflictException(
            "Reading a photo sends it to an outside service, and this account has not agreed to that yet. It is switched on in the account settings, under Outside services.",
            OutsideConsent.PhotoCode);
    }
}
