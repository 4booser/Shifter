using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Infrastructure.Repositories.Commands;

public class UserCommand : IUserCommand
{
    private readonly ShifterDbContext _db;
    
    public UserCommand(ShifterDbContext db)
        => _db = db;

    public async Task<bool> AddAsync(User user, CancellationToken ct)
    {
        await _db.Users.AddAsync(user, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public async Task<bool> StampLetterAsync(int userId, string month, string key, CancellationToken ct)
        => await _db.Users
            .Where(row => row.Id == userId
                && row.MonthlyLetter
                && (row.MonthlyLetterSent == null || row.MonthlyLetterSent != month))
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.MonthlyLetterSent, month)
                .SetProperty(row => row.LetterKey, row => row.LetterKey ?? key), ct) == 1;

    public Task DeleteAsync(User user, CancellationToken ct)
        // Leaving is one write: every step of it lands, or none does. Several
        // of the steps are statements that run at once rather than with the
        // final save, so without a transaction around the lot a failure at the
        // end left an account that still existed with its memberships, its
        // Telegram chat, its reviews and its swaps already gone, and the teams
        // it owned with nobody able to run them.
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts over, and must not find the last attempt's rows
            // waiting. It also lets go of whatever the caller had loaded: the
            // account row is handed back to the context below, on its own.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            await RemoveAsync(user, ct);

            await transaction.CommitAsync(ct);
        });

    private async Task RemoveAsync(User user, CancellationToken ct)
    {
        // The account's row first, the way binding a Telegram chat to it takes
        // it: a code typed into the bot at this moment is either written before
        // the chats below are cleared, or waits and finds no account to bind.
        // Taken the other way round, the two each held what the other wanted.
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT 1 FROM "Users" WHERE "Id" = {user.Id} FOR NO KEY UPDATE""", ct);

        // A team outlives its owner. Deleting the crew's whole rota because one
        // person closed their account would be the wrong answer, and leaving
        // the team pointing at a user who no longer exists was worse: the
        // invite code could never be rotated and the team could never be
        // deleted, so anybody who had ever seen the six-character code was in
        // for good. Ownership moves to the longest-standing manager, or failing
        // that the longest-standing member; a team with nobody left goes.
        await HandOverTeamsAsync(user.Id, ct);

        // These tables name a person by id without a foreign key, so nothing
        // cascades them: a deleted account would leave a Telegram chat still
        // bound to it, reviews naming it, and swap offers waiting on somebody
        // who no longer exists. Cleared explicitly, before the row they point
        // at goes.
        await _db.TelegramLinks
            .Where(link => link.UserId == user.Id)
            .ExecuteDeleteAsync(ct);

        await _db.GigReviews
            .Where(review => review.AuthorUserId == user.Id || review.TargetUserId == user.Id)
            .ExecuteDeleteAsync(ct);

        await _db.ShiftSwaps
            .Where(swap => swap.ProposerUserId == user.Id || swap.TargetUserId == user.Id)
            .ExecuteDeleteAsync(ct);

        _db.Users.Remove(user);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Passes on every team this person owns, or removes the ones nobody is left to run.</summary>
    private async Task HandOverTeamsAsync(int userId, CancellationToken ct)
    {
        // Every team this person is in is claimed before any of its people,
        // lowest id first: the team's row, then the member rows, is the order
        // every write that changes who is in a team takes them in. Taken the
        // other way round here, an owner closing their account and the heir
        // leaving at the same moment each held what the other wanted next,
        // until the database gave up on one of them a second later.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM "Teams"
            WHERE "OwnerUserId" = {userId}
               OR "Id" IN (SELECT "TeamId" FROM "TeamMembers" WHERE "UserId" = {userId})
            ORDER BY "Id"
            FOR NO KEY UPDATE
            """, ct);

        // The member rows of the person leaving go first, before any team is
        // loaded. They used to go last, by a statement the change tracker
        // never saw: the same rows had come in with their teams, removing the
        // account cascaded onto them, and the final save then tried to delete
        // rows that were already gone. Every owner's deletion failed on it.
        await _db.TeamMembers
            .Where(member => member.UserId == userId)
            .ExecuteDeleteAsync(ct);

        Team[] owned = await _db.Teams
            .Include(team => team.Members)
            .Where(team => team.OwnerUserId == userId)
            .ToArrayAsync(ct);

        foreach (Team team in owned)
        {
            // The same heir an owner leaving the team hands it to.
            TeamMember? heir = TeamSuccession.Heir(team, userId);

            if (heir is null)
            {
                _db.Teams.Remove(team);
                continue;
            }

            team.OwnerUserId = heir.UserId;
            heir.IsManager = true;
        }
    }

    public async Task SaveAsync(CancellationToken ct)
        => await _db.SaveChangesAsync(ct);

    public async Task SetMonthlyGoalAsync(int userId, decimal? goal, CancellationToken ct)
    {
        await _db.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.MonthlyGoal, goal), ct);
    }

    public async Task SetRestHoursAsync(int userId, double hours, CancellationToken ct)
    {
        await _db.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.RestHours, hours), ct);
    }

    public async Task SetColourPresetsAsync(int userId, string presets, CancellationToken ct)
    {
        await _db.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.ColourPresets, presets), ct);
    }

    public async Task SetTipJarAsync(int userId, decimal percent, decimal goal, DateOnly today, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(row => row.Id == userId, ct);

        if (user is null) return;

        // The day is stamped when the rule first starts and left alone after.
        // Changing the share should not restart the count and lose what has
        // been put aside so far; turning it off and on again should. The day
        // is the person's own, so tonight's tips after midnight count.
        if (percent > 0 && user.TipSavePercent <= 0) user.TipSaveFrom = today;
        if (percent <= 0) user.TipSaveFrom = null;

        user.TipSavePercent = percent;
        user.TipSaveGoal = goal;

        await _db.SaveChangesAsync(ct);
    }
}