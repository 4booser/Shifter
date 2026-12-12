using System.Reflection;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Application.Features.Teams.Services;
using Shifter.Infrastructure.Repositories.Interfaces;

using Xunit;

namespace Shifter.Tests;

/// <summary>The shared rota shows when people work.</summary>
public class RotaPrivacyTests
{
    /// <summary>Words that would mean money reached a screen it should not.</summary>
    private static readonly string[] Forbidden =
    [
        "pay", "paid", "earn", "salary", "wage", "rate", "amount", "money",
        "tip", "sale", "price", "deduction", "tax", "net", "gross", "holiday",
        "cost", "total", "percent", "currency", "goal", "payout",
    ];

    /// <summary>The whole of what a member can choose to publish: a total per shift, a total per person, a total per day, and…</summary>
    private static readonly string[] Earnings = ["pay", "earned", "shares_earnings"];

    public static TheoryData<Type> RotaTypes =>
    [
        typeof(RotaDto),
        typeof(RotaEntryDto),
        typeof(RotaMemberDto),
        typeof(RotaDayDto),
        typeof(RotaRow),
        typeof(RotaOfferDto),
        typeof(CoverShift),
        typeof(AcceptedCoverDto),
    ];

    /// <summary>Types that may not mention money at all, opt-in or otherwise.</summary>
    public static TheoryData<Type> MoneylessTypes =>
    [
        typeof(RotaDto),
        typeof(RotaOfferDto),
        typeof(CoverShift),
        typeof(AcceptedCoverDto),
    ];

    private static string[] Fields(Type type) => type
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(property => property.Name)
        .OrderBy(name => name)
        .ToArray();

    private static bool IsEarnings(string name) =>
        Earnings.Contains(name, StringComparer.OrdinalIgnoreCase);

    [Theory]
    [MemberData(nameof(RotaTypes))]
    public void NothingOnTheRotaIsNamedAfterMoneyExceptTheOptInTotals(Type type)
    {
        string[] offenders = Fields(type)
            .Where(name => !IsEarnings(name))
            .Where(name => Forbidden.Any(word =>
                name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"{type.Name} exposes {string.Join(", ", offenders)} on the shared rota.");
    }

    /// <summary>Decimal is the type money is kept in throughout this codebase, so its presence anywhere on the rota is the…</summary>
    [Theory]
    [MemberData(nameof(RotaTypes))]
    public void TheOnlyDecimalsOnTheRotaAreTheOptInTotals(Type type)
    {
        string[] offenders = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property =>
                property.PropertyType == typeof(decimal)
                || property.PropertyType == typeof(decimal?))
            .Select(property => property.Name)
            .Where(name => !IsEarnings(name))
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"{type.Name} carries a decimal ({string.Join(", ", offenders)}) on the shared rota.");
    }

    /// <summary>Sharing is per shift and per person.</summary>
    [Theory]
    [MemberData(nameof(MoneylessTypes))]
    public void SomeTypesMayNotMentionMoneyAtAll(Type type)
    {
        string[] offenders = Fields(type)
            .Where(name => Forbidden.Any(word =>
                name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"{type.Name} mentions {string.Join(", ", offenders)} and may not.");
    }

    /// <summary>Every opt-in total is nullable, because null is how "not shared" is said.</summary>
    [Fact]
    public void EveryOptInTotalCanBeNull()
    {
        (Type Type, string Field)[] totals =
        [
            (typeof(RotaEntryDto), "pay"),
            (typeof(RotaMemberDto), "earned"),
            (typeof(RotaDayDto), "earned"),
            (typeof(RotaRow), "Pay"),
        ];

        foreach ((Type type, string field) in totals)
        {
            PropertyInfo property = type.GetProperty(field)!;

            Assert.True(
                Nullable.GetUnderlyingType(property.PropertyType) is not null,
                $"{type.Name}.{field} must be nullable so it can say 'not shared'.");
        }
    }

    [Fact]
    public void ARotaEntryCarriesOnlyTheFactsOfTheShift()
    {
        // Pinned deliberately: widening this list is a decision about what the
        // whole team gets to see, and it should take a conscious edit here.
        // needs_cover was added knowingly — it is a fact about the schedule,
        // like the start time, and asking the team to take a shift is the
        // whole reason the shared rota exists.
        //
        // day_shift_id, is_mine and offers were added for the same reason: an
        // offer has to name which shift it is for, the owner has to be told
        // which shifts are theirs to hand over, and the answers to a cover
        // request are as much a fact about the schedule as the request itself.
        //
        // member_colour is how a crew tells each other apart down a column.
        // visibility and pay are the two that carry a decision rather than a
        // fact: visibility is only ever populated on the caller's own shifts,
        // and pay only for people who agreed to publish it.
        //
        // in_swap says only that a pending swap holds the shift, not with
        // whom: anybody in the team who asked to swap for it would be told as
        // much by the refusal, and the flag spares them the asking.
        Assert.Equal(
            [
                "colour", "date", "day_shift_id", "end_time", "hours", "in_swap", "is_mine",
                "member_colour", "member_id", "needs_cover", "offers", "pay",
                "shift_name", "start_time", "symbol", "visibility", "worked",
            ],
            Fields(typeof(RotaEntryDto)));
    }

    [Fact]
    public void AMemberSummaryReportsHoursDaysAndWhatTheyChoseToShare()
    {
        // hidden and private_by_default are about you and are sent to nobody
        // else; shares_earnings is about them and is what makes earned's null
        // readable — without it a closed book and an empty one look alike.
        //
        // trainee is about them and is sent to everybody, on purpose. Whether
        // somebody is still learning the room is not a confidence: every
        // person on that shift knows it by the second hour, and the rota
        // pretending otherwise only stops it from warning that a Friday night
        // has nobody on it who has closed before.
        //
        // trial_ends_on is the line inside that: the flag is the crew's
        // business, the date is yours. It is only ever set on your own row —
        // when your probation ends is between you and the place, and the
        // handler nulls it for everybody else.
        //
        // share_gigs is yours as well: whether the crew sees your gigs is a
        // setting of yours, and the gigs themselves say the rest.
        //
        // location_id too: which of your places this team is, a number only you
        // can read a name into, and null on everybody else's row.
        Assert.Equal(
            [
                "colour", "cover_requests", "days", "display_name", "earned",
                "hidden", "hours", "is_you", "location_id", "member_id", "private_by_default",
                "share_gigs", "shares_earnings", "trainee", "trial_ends_on",
            ],
            Fields(typeof(RotaMemberDto)));
    }

    /// <summary>The per-day view names who is free so a gap can be filled.</summary>
    [Fact]
    public void ADayReportsCoverageSpareHandsAndSharedTakings()
    {
        Assert.Equal(
            ["cover_requests", "date", "earned", "free", "hours", "on_shift"],
            Fields(typeof(RotaDayDto)));
    }

    /// <summary>Somebody busy elsewhere: when, and nothing about what the work is.</summary>
    [Fact]
    public void AnOutingIsHoursAndNotWhatKindOfWorkItIs()
    {
        // Whether it is one night or a seat somewhere for good used to travel
        // with it, and a rota saying "starts a permanent job" beside a name is
        // the manager learning somebody is leaving before they have said so.
        //
        // only_you is not about the work either: it marks the reader's own
        // outing that the crew is not shown, and is never true on anybody else's.
        Assert.Equal(["date", "end", "member_id", "only_you", "start"], Fields(typeof(RotaGigDto)));
        Assert.Equal(["Date", "End", "OnlyViewer", "Start", "UserId"], Fields(typeof(GigOuting)));
    }

    /// <summary>The row the database hands back.</summary>
    [Fact]
    public void TheDatabaseRowCarriesNoRate()
    {
        // LocationId stays on the server: it decides whether a row reaches a
        // team its owner tied to another place, and no entry carries it out.
        Assert.Equal(
            [
                "BreakMinutes", "Colour", "Date", "DayShiftId", "EndTime",
                "LocationId", "NeedsCover", "Pay", "ShiftName", "StartTime", "Symbol",
                "TeamVisible", "UserId", "Worked",
            ],
            Fields(typeof(RotaRow)));
    }

    // ==== The rule, written once ====

    [Fact]
    public void AShiftShownOnPurposeIsVisibleHoweverTheDefaultIsSet()
    {
        Assert.True(RotaVisibility.Allows(true, ownerPrivateByDefault: true));
        Assert.True(RotaVisibility.Allows(true, ownerPrivateByDefault: false));
    }

    [Fact]
    public void AShiftHiddenOnPurposeStaysHiddenHoweverTheDefaultIsSet()
    {
        Assert.False(RotaVisibility.Allows(false, ownerPrivateByDefault: false));
        Assert.False(RotaVisibility.Allows(false, ownerPrivateByDefault: true));
    }

    [Fact]
    public void SayingNothingFallsToTheOwnersDefault()
    {
        // "I have not said" is the honest answer for almost every shift, which
        // is why it is a third state rather than a yes or a no.
        Assert.True(RotaVisibility.Allows(null, ownerPrivateByDefault: false));
        Assert.False(RotaVisibility.Allows(null, ownerPrivateByDefault: true));
    }

    // ==== Work taken elsewhere ====

    private static readonly DateTime Then = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AnOutingThePersonAgreedToIsShownToACrewTheySaidMaySeeIt()
    {
        Assert.True(RotaVisibility.AllowsOuting(
            ownerSharesGigs: true, acceptedAt: Then, openedAt: Then));
    }

    [Fact]
    public void WithoutTheirSayAnOutingIsKeptFromTheCrew()
    {
        // Showing the crew one's shifts here says nothing about work taken
        // somewhere else: that has a switch of its own, and it starts off.
        Assert.False(RotaVisibility.AllowsOuting(
            ownerSharesGigs: false, acceptedAt: Then, openedAt: Then));
    }

    [Fact]
    public void AVenuesYesAloneIsNotAnOuting()
    {
        // Accepted by the venue, never opened by the person: they only asked.
        Assert.False(RotaVisibility.AllowsOuting(
            ownerSharesGigs: true, acceptedAt: Then, openedAt: null));
        Assert.False(RotaVisibility.IsOuting(acceptedAt: Then, openedAt: null));
    }

    [Fact]
    public void AReplyNobodyHasPickedIsNotAnOuting()
    {
        Assert.False(RotaVisibility.AllowsOuting(
            ownerSharesGigs: true, acceptedAt: null, openedAt: Then));
        Assert.False(RotaVisibility.AllowsOuting(
            ownerSharesGigs: true, acceptedAt: null, openedAt: null));
    }
}
