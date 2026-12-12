namespace Shifter.Application.Common.Repositories;

/// <summary>How many photos an account has had read today, kept where every process sees the same count and a restart does not clear it.</summary>
public interface IPhotoReadingCount
{
    /// <summary>Takes one of the day's <paramref name="limit"/> readings: false when they are all taken.</summary>
    public Task<bool> TakeAsync(int userId, DateOnly day, int limit, CancellationToken ct);

    /// <summary>Gives one back, for a reading that never came.</summary>
    public Task GiveBackAsync(int userId, DateOnly day, CancellationToken ct);
}
