using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Teams.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>Who runs a team, asked the same way by the door, the board, the code and the crew list.</summary>
public class TeamRolesTests
{
    private const int Owner = 1;
    private const int Manager = 2;
    private const int Member = 3;
    private const int Outsider = 4;

    private static readonly Team Bar = new()
    {
        Id = 10,
        Name = "Bar",
        OwnerUserId = Owner,
        InviteCode = "ABC234",
        Members =
        [
            new TeamMember { UserId = Owner, DisplayName = "Sam", Colour = "#6366F1" },
            new TeamMember { UserId = Manager, DisplayName = "Alex", Colour = "#D97706", IsManager = true },
            new TeamMember { UserId = Member, DisplayName = "Robin", Colour = "#0891B2" },
        ],
    };

    [Theory]
    [InlineData(Owner, true, false, true)]
    [InlineData(Manager, false, true, true)]
    [InlineData(Member, false, false, false)]
    [InlineData(Outsider, false, false, false)]
    public void Owner_and_managers_lead_and_nobody_else(int userId, bool owns, bool manages, bool leads)
    {
        Assert.Equal(owns, TeamRoles.Owns(Bar, userId));
        Assert.Equal(manages, TeamRoles.Manages(Bar, userId));
        Assert.Equal(leads, TeamRoles.Leads(Bar, userId));
    }

    [Fact]
    public void A_manager_flag_on_somebody_outside_the_team_counts_for_nothing()
    {
        Team team = new()
        {
            OwnerUserId = Owner,
            Name = "Bar",
            InviteCode = "ABC234",
            Members = [new TeamMember { UserId = Owner, DisplayName = "Sam", Colour = "#6366F1" }],
        };

        Assert.False(TeamRoles.Leads(team, Manager));
    }

    [Fact]
    public void The_owner_only_refusal_carries_the_route_reason_and_code()
    {
        var refused = Assert.Throws<ForbiddenException>(
            () => TeamRoles.RequireOwner(Bar, Manager, "Only the owner can change the code.", ErrorCodes.TeamOwnerOnly));

        Assert.Equal("Only the owner can change the code.", refused.Message);
        Assert.Equal(ErrorCodes.TeamOwnerOnly, refused.Code);

        TeamRoles.RequireOwner(Bar, Owner, "unused");
    }

    [Fact]
    public void The_lead_refusal_lets_the_owner_and_a_manager_through()
    {
        TeamRoles.RequireLead(Bar, Owner, "unused");
        TeamRoles.RequireLead(Bar, Manager, "unused");

        var refused = Assert.Throws<ForbiddenException>(
            () => TeamRoles.RequireLead(Bar, Member, "Only the owner or a manager may plan."));

        Assert.Null(refused.Code);
    }
}
