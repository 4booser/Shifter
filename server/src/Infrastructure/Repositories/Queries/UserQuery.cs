using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Infrastructure.Repositories.Queries;

public class UserQuery : IUserQuery
{
    private readonly ShifterDbContext _db;

    public UserQuery(ShifterDbContext db)
        => _db = db;

    public async Task<User?> GetByLoginAsync(string login, CancellationToken ct)
    {
        return await _db.Users.FirstOrDefaultAsync(u => u.Login == login, ct);
    }

    public async Task<User?> GetByGoogleSubjectAsync(string subject, CancellationToken ct)
    {
        return await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.GoogleSubject == subject, ct);
    }

    public async Task<User?> GetForUpdateAsync(int id, CancellationToken ct)
    {
        return await _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
    }

    public async Task<User?> GetByIdAsync(int id, CancellationToken ct)
    {
        return await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == id, ct);
    }

    public async Task<User?> GetByReferralCodeAsync(string code, CancellationToken ct)
    {
        return await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.ReferralCode == code, ct);
    }

    public Task<User[]> GetDemosOverAsync(DateTime now, int take, CancellationToken ct)
        => _db.Users
            .AsNoTracking()
            .Where(row => row.DemoUntil != null && row.DemoUntil < now)
            .OrderBy(row => row.Id)
            .Take(take)
            .ToArrayAsync(ct);

    public Task<User[]> GetAwaitingLetterAsync(string month, int take, CancellationToken ct)
        => _db.Users
            .AsNoTracking()
            .Where(user => user.MonthlyLetter
                && user.Email != null
                && (user.MonthlyLetterSent == null || user.MonthlyLetterSent != month))
            .Take(take)
            .ToArrayAsync(ct);
}
