using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>The shared rota of one team over a range of days: who is on, what is offered and swapped, and what each member lets the crew see.</summary>
public class RotaService
{
    private const int MaxRangeDays = 120;

    private readonly ITeamRepository _teams;
    private readonly Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext? _db;

    private readonly IUserQuery? _users;

    private readonly SwapService? _swaps;

    // The context is optional the same way the audit writer is: unit tests
    // build this service on a fake repository and simply get no outings, and
    // no swaps either.
    public RotaService(
        ITeamRepository teams,
        Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext? db = null,
        IUserQuery? users = null,
        SwapService? swaps = null)
    {
        _teams = teams;
        _db = db;
        _users = users;
        _swaps = swaps;
    }

    public async Task<RotaDto> GetAsync(GetRotaDto request, CancellationToken ct)
    {
        if (request.From > request.To)
            throw new ValidationException("Range start must not be after its end.", ErrorCodes.RangeOrder);

        if (request.To.DayNumber - request.From.DayNumber > MaxRangeDays)
            throw new ValidationException($"At most {MaxRangeDays} days at a time.", ErrorCodes.RangeTooLong);

        // Membership is enforced by the lookup itself: a non-member gets null
        // here and never reaches the rota.
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        TeamMember[] members = (team.Members ?? []).OrderBy(m => m.DisplayName).ToArray();

        // A crew's rates are the most sensitive thing this application holds
        // about anybody other than the person holding the phone, and a team
        // owner sees all of them. TOTP is optional for an ordinary account and
        // ought not to be for that.
        //
        // A soft block rather than a lock-out: the rota, the hours and the
        // cover requests are all still there, and only other people's money is
        // withheld. Shutting somebody out of a team they own to make a point
        // about security would be making the point at the wrong person.
        // Without a user query — a unit test on fakes — nothing is withheld:
        // the guard is about a real account's real second factor, and a test
        // about rota arithmetic should not have to set one up.
        bool guarded = _users is null
            || (await _users.GetByIdAsync(request.UserId, ct))?.TotpEnabledAt is not null;

        RotaRow[] rows = await _teams.GetRotaAsync(
            members.Select(member => member.UserId).ToArray(),
            request.UserId,
            // You are in the sharing set whether or not you share: it is your
            // own money, and a rota that hid your totals from you would be a
            // strange thing to open.
            members
                .Where(member => member.UserId == request.UserId
                    || (member.ShareEarnings && guarded))
                .Select(member => member.UserId)
                .ToArray(),
            members
                .Where(member => member.PrivateByDefault)
                .Select(member => member.UserId)
                .ToArray(),
            request.From,
            request.To,
            ct,
            TeamPlaces.Of(members));

        Dictionary<int, TeamMember> byUser = members.ToDictionary(member => member.UserId);

        CoverOffer[] offers = await _teams.GetOffersAsync(
            team.Id, request.From, request.To, ct);

        // Grouped once rather than filtered per entry: a fortnight of a busy
        // rota is hundreds of entries and the scan would repeat for each.
        Dictionary<int, List<CoverOffer>> offersByShift = offers
            .Where(offer => offer.DayShiftId is not null)
            .GroupBy(offer => offer.DayShiftId!.Value)
            .ToDictionary(group => group.Key, group => group.ToList());

        RotaRow[] shown = rows
            .Where(row => byUser.ContainsKey(row.UserId))
            // The query has already left out what the crew may not see, so
            // that a hidden shift never leaves the database. The rule is
            // RotaVisibility's all the same, and every row is put to it once
            // more on the way out: the query's own wording of it can then only
            // ever be the stricter of the two, never the one that decides.
            .Where(row => row.UserId == request.UserId
                || RotaVisibility.Allows(row.TeamVisible, byUser[row.UserId].PrivateByDefault))
            // And the place, put to every row the same way, the reader's own
            // included: a team bound to the bar shows nobody the café.
            .Where(row => TeamPlaces.Allows(byUser[row.UserId], row.LocationId))
            .ToArray();

        // Only a shift still to be worked can be put into a swap, so only
        // those are asked about.
        HashSet<int> promised = _swaps is null
            ? []
            : await _swaps.PromisedAsync(
                shown
                    .Where(row => !row.Worked)
                    .Select(row => (row.DayShiftId, row.UserId, row.Date))
                    .ToArray(),
                team,
                ct);

        RotaEntryDto[] entries = shown
            .Select(row =>
            {
                double hours = PaidHours(row);

                List<CoverOffer> raised = offersByShift.GetValueOrDefault(row.DayShiftId, []);

                bool mine = row.UserId == request.UserId;

                return new RotaEntryDto(
                    row.DayShiftId,
                    byUser[row.UserId].Id,
                    row.Date,
                    row.ShiftName,
                    row.Symbol,
                    row.Colour,
                    byUser[row.UserId].Colour,
                    row.StartTime.ToString("HH:mm"),
                    row.EndTime.ToString("HH:mm"),
                    Math.Round(hours, 2),
                    row.Worked,
                    row.NeedsCover,
                    mine,
                    // What you are keeping back is your business; what somebody
                    // else is keeping back is theirs, and they are not sent it.
                    mine ? Visibility(row.TeamVisible) : null,
                    row.Pay is null ? null : Kopecks.Round(row.Pay.Value),
                    raised
                        .Select(offer => CoverRules.ToDto(
                            offer,
                            byUser.GetValueOrDefault(offer.ClaimantUserId),
                            request.UserId))
                        .ToArray(),
                    promised.Contains(row.DayShiftId));
            })
            .OrderBy(entry => entry.date)
            .ThenBy(entry => entry.start_time)
            .ToArray();

        RotaMemberDto[] summary = members
            .Select(member =>
            {
                RotaEntryDto[] theirs = entries
                    .Where(entry => entry.member_id == member.Id)
                    .ToArray();

                bool you = member.UserId == request.UserId;

                return new RotaMemberDto(
                    member.Id,
                    member.DisplayName,
                    you,
                    member.Colour,
                    Math.Round(theirs.Sum(entry => entry.hours), 2),
                    theirs.Select(entry => entry.date).Distinct().Count(),
                    theirs.Count(entry => entry.needs_cover),
                    member.ShareEarnings,
                    member.Trainee,
                    // Null and zero are different answers: null is "not shared",
                    // zero is "shared, and it was a quiet month".
                    theirs.Any(entry => entry.pay is not null)
                        ? Kopecks.Round(theirs.Sum(entry => entry.pay ?? 0m))
                        : null,
                    you
                        ? theirs.Count(entry => Hidden(entry.visibility, member.PrivateByDefault))
                        : null,
                    you ? member.PrivateByDefault : null,
                    you ? member.TrialEndsOn : null,
                    you ? member.ShareGigs : null,
                    you ? member.LocationId : null);
            })
            .ToArray();

        // A colleague who took a gig that week is a colleague who cannot
        // cover your Saturday: the rota is exactly where that matters. Only
        // the hours travel, and only for somebody who lets the crew see them.
        // Your own are always there, marked where the crew is not shown them,
        // so that what you see is never mistaken for what they see.
        var memberByUser = members.ToDictionary(member => member.UserId, member => member.Id);

        GigOuting[] outings = _db is null
            ? []
            : await GigOutings.ForCrewAsync(_db, members, request.From, request.To, ct, request.UserId);

        RotaGigDto[] gigOutings = outings
            .Select(outing => new RotaGigDto(
                memberByUser[outing.UserId],
                outing.Date.ToString("yyyy-MM-dd"),
                outing.Start.ToString("HH:mm"),
                outing.End.ToString("HH:mm"),
                outing.OnlyViewer))
            .ToArray();

        return new RotaDto(
            team.Id,
            team.Name,
            summary,
            entries,
            Days(request, summary, entries),
            gigOutings,
            // Only worth saying where there is somebody else's money to
            // withhold: a crew of one has nothing hidden from them.
            !guarded && members.Any(member => member.ShareEarnings && member.UserId != request.UserId));
    }

    /// <summary>Day by day across the whole team: how many are on, who is free, and how many shifts are looking for cover.</summary>
    private static RotaDayDto[] Days(
        GetRotaDto request,
        RotaMemberDto[] members,
        RotaEntryDto[] entries)
    {
        List<RotaDayDto> days = [];

        for (DateOnly date = request.From; date <= request.To; date = date.AddDays(1))
        {
            RotaEntryDto[] onDate = entries.Where(entry => entry.date == date).ToArray();
            int[] working = onDate.Select(entry => entry.member_id).Distinct().ToArray();

            days.Add(new RotaDayDto(
                date,
                working.Length,
                members
                    .Where(member => !working.Contains(member.member_id))
                    .Select(member => member.display_name)
                    .ToArray(),
                Math.Round(onDate.Sum(entry => entry.hours), 2),
                onDate.Count(entry => entry.needs_cover),
                onDate.Any(entry => entry.pay is not null)
                    ? Kopecks.Round(onDate.Sum(entry => entry.pay ?? 0m))
                    : null));
        }

        return [.. days];
    }

    /// <summary>The three states as a word, because true/false/null is not one.</summary>
    private static string Visibility(bool? visible) => visible switch
    {
        true => "shown",
        false => "hidden",
        _ => "default",
    };

    /// <summary>Whether the crew is missing this one, default included.</summary>
    private static bool Hidden(string? visibility, bool privateByDefault) => visibility switch
    {
        "hidden" => true,
        "default" => privateByDefault,
        _ => false,
    };

    /// <summary>The same arithmetic DayShift uses, applied to the projected row: clock time wrapping past midnight, less the…</summary>
    private static double PaidHours(RotaRow row)
    {
        TimeSpan span = row.EndTime - row.StartTime;

        if (span < TimeSpan.Zero) span += TimeSpan.FromDays(1);

        TimeSpan paid = span - TimeSpan.FromMinutes(row.BreakMinutes);

        return paid < TimeSpan.Zero ? 0 : paid.TotalHours;
    }
}
