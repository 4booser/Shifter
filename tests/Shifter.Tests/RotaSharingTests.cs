using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

using Xunit;

namespace Shifter.Tests;

/// <summary>Which people the rota handler classifies as sharing, and which as hiding by default.</summary>
public class RotaSharingTests
{
    private const int Caller = 1;
    private const int Sharer = 2;
    private const int Quiet = 3;
    private const int TeamId = 10;

    private readonly FakeTeamRepository _teams = new();

    public RotaSharingTests()
    {
        _teams.Teams.Add(new Team
        {
            Id = TeamId,
            Name = "Bar",
            OwnerUserId = Caller,
            InviteCode = "ABC234",
            Members =
            [
                new TeamMember
                {
                    Id = 1, TeamId = TeamId, UserId = Caller,
                    DisplayName = "Sam", Colour = "#6366F1",
                    ShareEarnings = false, PrivateByDefault = true,
                },
                new TeamMember
                {
                    Id = 2, TeamId = TeamId, UserId = Sharer,
                    DisplayName = "Alex", Colour = "#D97706",
                    ShareEarnings = true, PrivateByDefault = false,
                },
                new TeamMember
                {
                    Id = 3, TeamId = TeamId, UserId = Quiet,
                    DisplayName = "Robin", Colour = "#0891B2",
                    ShareEarnings = false, PrivateByDefault = false,
                },
            ],
        });
    }

    private async Task Load() => await new GetRotaHandler(_teams).Handle(
        new GetRotaDto(Caller, TeamId, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)),
        CancellationToken.None);

    /// <summary>You are in the sharing set whether or not you share, because it is your own money and a rota that hid your…</summary>
    [Fact]
    public async Task PayIsReadForYouAndForWhoeverOptedIn()
    {
        await Load();

        Assert.Equal([Caller, Sharer], [.. _teams.LastSharingUserIds.Order()]);
    }

    [Fact]
    public async Task PayIsNotReadForSomebodyWhoHasNotOptedIn()
    {
        await Load();

        Assert.DoesNotContain(Quiet, _teams.LastSharingUserIds);
    }

    /// <summary>Switching sharing off has to take the person back out of the set — a flag read once and cached would keep…</summary>
    [Fact]
    public async Task TurningSharingOffClosesTheBooksAgain()
    {
        _teams.Teams[0].Members!.First(m => m.UserId == Sharer).ShareEarnings = false;

        await Load();

        Assert.Equal([Caller], _teams.LastSharingUserIds);
    }

    [Fact]
    public async Task OnlyThePeopleWhoHideByDefaultAreListedAsHiding()
    {
        await Load();

        Assert.Equal([Caller], _teams.LastPrivateUserIds);
    }

    private static RotaRow Row(int id, int userId, bool? teamVisible) => new(
        id, userId, new DateOnly(2026, 9, 10), "Вечер", null, null,
        new TimeOnly(18, 0), new TimeOnly(23, 0), 0, false, false, teamVisible, null);

    /// <summary>
    /// The query leaves out what the crew may not see, so that a hidden shift
    /// never leaves the database. The rule is RotaVisibility's all the same,
    /// and the handler puts every row to it once more: a query that came to
    /// disagree with the rule would otherwise be the one that decided.
    /// </summary>
    [Fact]
    public async Task ARowTheQueryLetThroughIsStillPutToTheRule()
    {
        _teams.Teams[0].Members!.First(m => m.UserId == Quiet).PrivateByDefault = true;

        _teams.RotaRows.AddRange(
        [
            Row(1, Sharer, teamVisible: null),
            // Hidden on purpose by somebody who shows the rest.
            Row(2, Sharer, teamVisible: false),
            // Said nothing about, by somebody who hides by default.
            Row(3, Quiet, teamVisible: null),
            // Shown on purpose by the same person.
            Row(4, Quiet, teamVisible: true),
            // The reader's own, hidden from the crew and still theirs to see.
            Row(5, Caller, teamVisible: false),
        ]);

        RotaDto rota = await new GetRotaHandler(_teams).Handle(
            new GetRotaDto(Caller, TeamId, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)),
            CancellationToken.None);

        Assert.Equal([1, 4, 5], [.. rota.entries.Select(entry => entry.day_shift_id)]);
    }
}
