using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Tax;

/// <summary>The person's own tax arrangement, one a year: kept, changed and dropped. No money is worked out here, so it reads and writes its one table straight through the context.</summary>
public sealed class TaxProfiles
{
    private readonly ShifterDbContext _db;

    public TaxProfiles(ShifterDbContext db) => _db = db;

    public async Task<TaxProfile?> GetAsync(int userId, int year, CancellationToken ct)
        => await _db.TaxProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.UserId == userId && row.Year == year, ct);

    public sealed record SaveDto(
        string name,
        int year,
        decimal? percent,
        decimal? fixed_monthly,
        decimal? social_monthly,
        decimal? annual_limit,
        string? basis);

    public async Task<TaxProfile> SaveAsync(int userId, SaveDto request, CancellationToken ct)
    {
        var name = (request.name ?? string.Empty).Trim();

        if (name.Length is 0 or > TaxProfile.NameMax)
            throw new ValidationException("Give the arrangement a name.", ErrorCodes.FieldRequired);

        if (request.year is < 2000 or > 2100)
            throw new ValidationException("That is not a year.", ErrorCodes.YearFormat);

        // A negative rate or a negative ceiling is somebody's typo, and a typo
        // here produces a confident wrong figure about what they owe.
        if (request.percent is < 0m or > 100m)
            throw new ValidationException("A rate is between 0 and 100 per cent.", ErrorCodes.PercentRange);

        if (request.fixed_monthly < 0m || request.social_monthly < 0m || request.annual_limit < 0m)
            throw new ValidationException("These cannot be negative.", ErrorCodes.MoneyNegative);

        var profile = await _db.TaxProfiles
            .FirstOrDefaultAsync(row => row.UserId == userId && row.Year == request.year, ct);

        if (profile is null)
        {
            profile = new TaxProfile { UserId = userId, Name = name, Year = request.year };

            _db.TaxProfiles.Add(profile);
        }

        profile.Name = name;
        profile.Percent = request.percent;
        profile.FixedMonthly = request.fixed_monthly;
        profile.SocialMonthly = request.social_monthly;
        profile.AnnualLimit = request.annual_limit;
        profile.Basis = request.basis == "earned" ? "earned" : "paid";
        profile.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return profile;
    }

    public async Task DeleteAsync(int userId, int year, CancellationToken ct)
    {
        await _db.TaxProfiles
            .Where(row => row.UserId == userId && row.Year == year)
            .ExecuteDeleteAsync(ct);
    }
}
