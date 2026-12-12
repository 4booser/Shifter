using Shifter.Domain.Entities;

namespace Shifter.Application.Common.Repositories;

public interface IUserQuery
{
    public Task<User?> GetByLoginAsync(string login, CancellationToken ct);
    public Task<User?> GetByIdAsync(int id, CancellationToken ct);
    public Task<User?> GetByGoogleSubjectAsync(string subject, CancellationToken ct);

    /// <summary>Tracked, for the handlers that change the account.</summary>
    public Task<User?> GetForUpdateAsync(int id, CancellationToken ct);

    /// <summary>The account an invite link names, by its referral code; null for a code nobody has.</summary>
    public Task<User?> GetByReferralCodeAsync(string code, CancellationToken ct);

    /// <summary>Demonstration accounts whose time ran out before <paramref name="now"/>, oldest first, at most <paramref name="take"/>.</summary>
    public Task<User[]> GetDemosOverAsync(DateTime now, int take, CancellationToken ct);

    /// <summary>People who asked for the monthly letter and have not had the one for <paramref name="month"/>, at most <paramref name="take"/>.</summary>
    public Task<User[]> GetAwaitingLetterAsync(string month, int take, CancellationToken ct);
}
