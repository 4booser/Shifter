using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Infrastructure.Repositories.Commands;

public sealed class PhotoReadingCount : IPhotoReadingCount
{
    private readonly ShifterDbContext _db;

    public PhotoReadingCount(ShifterDbContext db) => _db = db;

    public async Task<bool> TakeAsync(int userId, DateOnly day, int limit, CancellationToken ct)
    {
        if (limit <= 0) return false;

        // Earlier days are nobody's business now: an account keeps one row.
        await _db.PhotoReadings
            .Where(row => row.UserId == userId && row.Day < day)
            .ExecuteDeleteAsync(ct);

        // One statement, so ten photos sent at once, to one process or to
        // several, take ten slots and no more: the row is counted up only
        // while it is under the limit, and a row that is not there yet is
        // the first reading of the day.
        try
        {
            int taken = await _db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "PhotoReadings" ("UserId", "Day", "Count") VALUES ({userId}, {day}, 1)
                ON CONFLICT ("UserId", "Day") DO UPDATE SET "Count" = "PhotoReadings"."Count" + 1
                WHERE "PhotoReadings"."Count" < {limit}
                """,
                ct);

            return taken == 1;
        }
        catch (Exception refused) when (AccountGone.Is(refused))
        {
            // The account went after the request was let in.
            throw AccountGone.Refusal();
        }
    }

    public Task GiveBackAsync(int userId, DateOnly day, CancellationToken ct)
        => _db.PhotoReadings
            .Where(row => row.UserId == userId && row.Day == day && row.Count > 0)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Count, row => row.Count - 1), ct);
}
