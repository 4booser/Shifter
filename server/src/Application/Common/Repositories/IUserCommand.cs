using Shifter.Domain.Entities;

namespace Shifter.Application.Common.Repositories;

public interface IUserCommand
{
    public Task<bool> AddAsync(User user, CancellationToken ct);

    /// <summary>Undoes a registration whose token could not be stored.</summary>
    public Task DeleteAsync(User user, CancellationToken ct);

    public Task SetMonthlyGoalAsync(int userId, decimal? goal, CancellationToken ct);

    /// <summary>The rest between shifts this person counts as enough, in hours.</summary>
    public Task SetRestHoursAsync(int userId, double hours, CancellationToken ct);

    /// <summary>The colours this person saved to reuse, as a JSON array.</summary>
    public Task SetColourPresetsAsync(int userId, string presets, CancellationToken ct);

    /// <summary>A share of tips to put aside, and what for, counted from <paramref name="today"/> when it first starts.</summary>
    public Task SetTipJarAsync(int userId, decimal percent, decimal goal, DateOnly today, CancellationToken ct);

    /// <summary>Marks <paramref name="month"/>'s letter as sent to the person, giving them <paramref name="key"/> to stop the letters with if they have none yet, in one statement and only while that month is not marked already. False when somebody else marked it first, or the person stopped the letters in between.</summary>
    public Task<bool> StampLetterAsync(int userId, string month, string key, CancellationToken ct);

    /// <summary>Persists changes to a user the query layer handed back tracked.</summary>
    public Task SaveAsync(CancellationToken ct);
}