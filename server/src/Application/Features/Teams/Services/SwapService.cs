using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Teams.Services;

/// <summary>Swaps: two shifts traded between two people who both said yes.</summary>
public sealed class SwapService
{
    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;
    private readonly AppClock _clock;

    public SwapService(ShifterDbContext db, IPushNotifier push, AppClock clock)
    {
        _db = db;
        _push = push;
        _clock = clock;
    }

    public async Task<SwapDto[]> MineAsync(int userId, int teamId, CancellationToken ct)
    {
        var team = await MemberAsync(teamId, userId, ct);

        var swaps = await _db.ShiftSwaps
            .AsNoTracking()
            .Where(swap => swap.TeamId == teamId
                && (swap.ProposerUserId == userId || swap.TargetUserId == userId))
            .OrderByDescending(swap => swap.CreatedAt)
            .Take(50)
            .ToArrayAsync(ct);

        await CallOffAsync(swaps, team, ct);

        var names = await NamesAsync(teamId, ct);

        return swaps.Select(swap => ToDto(swap, userId, names)).ToArray();
    }

    public async Task<SwapDto> ProposeAsync(int userId, int teamId, SwapProposeDto request, CancellationToken ct)
    {
        if (request is null)
            throw new ValidationException("Nothing to swap.", ErrorCodes.SwapEmpty);

        var team = await MemberAsync(teamId, userId, ct);

        // Each shift is looked for only among the ones the caller may name,
        // and anything else is one and the same "does not exist": somebody
        // else's shift, a shift outside the team, one a colleague keeps from
        // the crew, and a number nothing was ever given. Checked after the
        // shift was found, each of those had an answer of its own, and the
        // difference between them said what was behind the number.
        var mine = await _db.DayShifts
            .AsNoTracking()
            .Include(entry => entry.Shift)
            .Include(entry => entry.Day)
            .FirstOrDefaultAsync(entry => entry.Id == request.my_day_shift_id && entry.Day!.UserId == userId, ct)
            ?? throw Missing();

        // A shift of the caller's from a place this team is not, where they
        // bound it to one, is not on this rota and is not offered through it:
        // the bar is not told about the café by way of a swap.
        if (!TeamPlaces.Allows(
                (team.Members ?? []).FirstOrDefault(member => member.UserId == userId),
                mine.Shift?.LocationId))
            throw Missing();

        // The caller's own shifts they know already, so this one may say what it is.
        if (await _db.DayShifts.AnyAsync(
                entry => entry.Id == request.their_day_shift_id && entry.Day!.UserId == userId, ct))
            throw new ValidationException("Both shifts are yours — that is a move, not a swap.", ErrorCodes.SwapOwn);

        int[] crew = (team.Members ?? [])
            .Select(member => member.UserId)
            .Where(member => member != userId)
            .ToArray();

        var theirs = await _db.DayShifts
            .AsNoTracking()
            .Include(entry => entry.Shift)
            .Include(entry => entry.Day)
            .FirstOrDefaultAsync(
                entry => entry.Id == request.their_day_shift_id && crew.Contains(entry.Day!.UserId), ct)
            ?? throw Missing();

        var mineDay = mine.Day!;
        var theirDay = theirs.Day!;
        var targetUserId = theirDay.UserId;

        // The shift being asked for has to be one the caller can actually see
        // on the rota. Without this, hiding a shift from the crew stops
        // working the moment somebody walks the ids: the proposal succeeds and
        // hands its name and hours straight back in the reply. It comes
        // before anything is said about the shift's state, so whether it was
        // worked or its day has gone is told only about a shift the caller
        // is shown anyway.
        if (!Visible(theirs, team, targetUserId))
            throw Missing();

        // Only what is still ahead can change hands. A swap ends with both
        // placements deleted, and a shift already worked is hours, pay and
        // tips that would go with it. The clients never offer one; this is
        // for the request that does not come from their form.
        if (mine.Worked || theirs.Worked)
            throw new ValidationException(
                "That shift has already been worked, so it cannot be swapped.", "swap.worked");

        var today = await TodayOfAsync([userId, targetUserId], _clock.UtcNow, ct);

        if (mineDay.Date < today(userId) || theirDay.Date < today(targetUserId))
            throw new ValidationException(
                "That day has already passed, so the shift cannot be swapped.", "swap.past");

        // A shift already promised elsewhere cannot be promised again — for as
        // long as that promise can still be kept. An offer that has run out is
        // called off here rather than left holding this shift until one of the
        // two people in it happens to open their list.
        ShiftSwap[] promised = await _db.ShiftSwaps
            .AsNoTracking()
            .Where(swap => swap.Status == SwapStatus.Pending
                && (swap.ProposerDayShiftId == mine.Id
                    || swap.TargetDayShiftId == mine.Id
                    || swap.ProposerDayShiftId == theirs.Id
                    || swap.TargetDayShiftId == theirs.Id))
            .ToArrayAsync(ct);

        await CallOffAsync(promised, team, ct);

        if (promised.Any(swap => swap.Status == SwapStatus.Pending))
            throw new ConflictException("One of those shifts is already in a pending swap.", "swap.busy");

        var swap = new ShiftSwap
        {
            TeamId = teamId,
            ProposerUserId = userId,
            TargetUserId = targetUserId,
            ProposerDayShiftId = mine.Id,
            TargetDayShiftId = theirs.Id,
            ProposerDate = mineDay.Date,
            ProposerShiftName = mine.Shift?.Name ?? "Смена",
            ProposerStart = mine.StartTime,
            ProposerEnd = mine.EndTime,
            TargetDate = theirDay.Date,
            TargetShiftName = theirs.Shift?.Name ?? "Смена",
            TargetStart = theirs.StartTime,
            TargetEnd = theirs.EndTime,
            Note = CleanNote(request.note),
        };

        _db.ShiftSwaps.Add(swap);
        await _db.SaveChangesAsync(ct);

        var names = await NamesAsync(teamId, ct);

        await _push.NotifyAsync(
            targetUserId,
            language => language switch
            {
                "ru" => ("Предлагают обмен", $"«{team.Name}», {names.GetValueOrDefault(userId, "коллега")}: ваша {swap.TargetDate:dd.MM} за их {swap.ProposerDate:dd.MM}."),
                "uk" => ("Пропонують обмін", $"«{team.Name}», {names.GetValueOrDefault(userId, "колега")}: ваша {swap.TargetDate:dd.MM} за їхню {swap.ProposerDate:dd.MM}."),
                _ => ("A swap is offered", $"{team.Name}, {names.GetValueOrDefault(userId, "a colleague")}: your {swap.TargetDate:dd.MM} for their {swap.ProposerDate:dd.MM}."),
            },
            TeamRules.ScheduleOf(teamId),
            ct);

        return ToDto(swap, userId, names);
    }

    /// <summary>Of these placements, the ones a pending swap still holds, in any team.</summary>
    /// <remarks>
    /// The question an offer is put before it is made, asked ahead of it for
    /// the rota: a shift held here would only be refused with "swap.busy", so
    /// the clients leave it out of what a new swap can be made of. An offer
    /// that can no longer be agreed to is called off on the way, exactly as
    /// a new offer would call it off, and then holds nothing.
    ///
    /// Asked on every read of a rota, so it is kept cheap. A day already gone
    /// everywhere on Earth cannot be swapped and is not asked about: nobody's
    /// date is earlier than the day before UTC's. And a swap that holds a
    /// shift has the shift's owner as one of its two people, which lets the
    /// lookup go by the indexed people rather than read every swap ever made.
    /// </remarks>
    public async Task<HashSet<int>> PromisedAsync(
        IReadOnlyCollection<(int DayShiftId, int OwnerUserId, DateOnly Date)> shifts,
        Team team,
        CancellationToken ct)
    {
        DateOnly earliest = DateOnly.FromDateTime(_clock.UtcNow).AddDays(-1);

        var ahead = shifts.Where(shift => shift.Date >= earliest).ToArray();

        if (ahead.Length == 0) return [];

        int?[] ids = ahead.Select(shift => (int?)shift.DayShiftId).Distinct().ToArray();
        int[] owners = ahead.Select(shift => shift.OwnerUserId).Distinct().ToArray();

        ShiftSwap[] promised = await _db.ShiftSwaps
            .AsNoTracking()
            .Where(swap => swap.Status == SwapStatus.Pending
                && (owners.Contains(swap.ProposerUserId) || owners.Contains(swap.TargetUserId))
                && (ids.Contains(swap.ProposerDayShiftId) || ids.Contains(swap.TargetDayShiftId)))
            .ToArrayAsync(ct);

        await CallOffAsync(promised, team, ct);

        return promised
            .Where(swap => swap.Status == SwapStatus.Pending)
            .SelectMany(swap => new[] { swap.ProposerDayShiftId, swap.TargetDayShiftId })
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToHashSet();
    }

    /// <summary>The target's yes: both placements go, both people are asked to place the other's.</summary>
    public async Task<SwapDto> AcceptAsync(int userId, int teamId, int swapId, CancellationToken ct)
    {
        var team = await MemberAsync(teamId, userId, ct);

        var swap = await Pending(teamId, swapId, ct);

        if (swap.TargetUserId != userId)
            throw new ForbiddenException("Only the person asked can accept a swap.", ErrorCodes.SwapNotAsked);

        DateTime now = _clock.UtcNow;

        // A shift offered inside the team is the team's to agree to only
        // while the person who offered it is in it. Somebody who has left
        // cannot take the offer back or even see it any more, and a yes now
        // would take a shift off the calendar of a person the team no longer
        // has. Leaving calls such offers off; this answers one that is still
        // waiting all the same, the way an offer to cover from somebody who
        // has left is answered.
        if ((team.Members ?? []).All(member => member.UserId != swap.ProposerUserId))
        {
            await _db.ShiftSwaps
                .Where(row => row.Id == swapId && row.Status == SwapStatus.Pending)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(row => row.Status, SwapStatus.Cancelled)
                        .SetProperty(row => row.RespondedAt, now),
                    ct);

            throw new ConflictException(TeamRules.LeftMessage, TeamRules.LeftCode);
        }
        var today = await TodayOfAsync([swap.ProposerUserId, swap.TargetUserId], now, ct);

        // The yes, both days moving and both placements leaving are one
        // write: all of it lands or none of it does. Done as separate
        // statements, a failure between them left a swap marked accepted with
        // the shifts still standing, and nothing would ever put that right.
        Refusal? refused = await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts over, and must not find the last attempt's rows waiting.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // The answer is claimed first, by a write that only lands while
            // the offer is still waiting. Two answers arriving together queue
            // on this row, and the second finds it answered and stops here
            // having touched nothing.
            int claimed = await _db.ShiftSwaps
                .Where(row => row.Id == swapId && row.TeamId == teamId && row.Status == SwapStatus.Pending)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(row => row.Status, SwapStatus.Accepted)
                        .SetProperty(row => row.RespondedAt, now)
                        .SetProperty(row => row.ProposerDayShiftId, (int?)null)
                        .SetProperty(row => row.TargetDayShiftId, (int?)null),
                    ct);

            if (claimed == 0) return Refusal.Answered;

            // Both placements as they stand now, which is not always how they
            // stood when the offer was made: days go by, the close job writes
            // a shift down as worked, an owner takes one off the calendar.
            int[] ids = new[] { swap.ProposerDayShiftId, swap.TargetDayShiftId }
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .ToArray();

            Standing[] standing = await StandingAsync(ids, ct);

            Refusal? unfit = Unfit(swap, standing, today);

            if (unfit is not null) return unfit;

            int[] dayIds = standing.Select(entry => entry.DayId).Distinct().ToArray();

            // Moved first, and by hand: a delete run here leaves no entity for
            // anything to count, and a screen holding either day would put the
            // shift back with its next save.
            await _db.Days
                .Where(day => dayIds.Contains(day.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(day => day.Version, day => day.Version + 1), ct);

            // Only what is still unworked, and both or neither: the close job
            // can get to a shift between the look above and this line, and a
            // shift it closed stays where it is.
            int removed = await _db.DayShifts
                .Where(entry => ids.Contains(entry.Id) && !entry.Worked)
                .ExecuteDeleteAsync(ct);

            if (removed != ids.Length)
            {
                // Something got to a shift between the look and the delete,
                // and which it was decides what the person is told. A shift
                // the close job wrote down is still standing: the delete
                // passed it over. One its owner took off the calendar is not
                // there at all, and "already worked" is the wrong thing to
                // say about a shift nobody worked.
                int passedOver = await _db.DayShifts.CountAsync(entry => ids.Contains(entry.Id), ct);

                return removed + passedOver == ids.Length ? Refusal.Worked : Refusal.Gone;
            }

            await transaction.CommitAsync(ct);

            return null;
        });

        if (refused is not null)
        {
            // Leaving without a commit undid the claim, so the offer is
            // waiting again. One that can never be agreed to is called off
            // instead, or it would sit in both lists with a button that only
            // ever refuses.
            if (refused != Refusal.Answered)
            {
                await _db.ShiftSwaps
                    .Where(row => row.Id == swapId && row.Status == SwapStatus.Pending)
                    .ExecuteUpdateAsync(
                        set => set
                            .SetProperty(row => row.Status, SwapStatus.Cancelled)
                            .SetProperty(row => row.RespondedAt, now),
                        ct);
            }

            throw new ConflictException(refused.Message, refused.Code);
        }

        swap.Status = SwapStatus.Accepted;
        swap.RespondedAt = now;

        // Only once it is committed: a notice about a swap that then rolled
        // back would send two people to place shifts nobody gave up.
        await _push.NotifyAsync(
            swap.ProposerUserId,
            language => language switch
            {
                "ru" => ("Обмен принят 🤝", $"Ваша {swap.ProposerDate:dd.MM} ушла, поставьте себе {swap.TargetDate:dd.MM} «{swap.TargetShiftName}»."),
                "uk" => ("Обмін прийнято 🤝", $"Ваша {swap.ProposerDate:dd.MM} пішла, поставте собі {swap.TargetDate:dd.MM} «{swap.TargetShiftName}»."),
                _ => ("Swap accepted 🤝", $"Your {swap.ProposerDate:dd.MM} is gone; place {swap.TargetDate:dd.MM} “{swap.TargetShiftName}”."),
            },
            "/dashboard",
            ct);

        await _push.NotifyAsync(
            swap.TargetUserId,
            language => language switch
            {
                "ru" => ("Обмен закрыт 🤝", $"Поставьте себе {swap.ProposerDate:dd.MM} «{swap.ProposerShiftName}»."),
                "uk" => ("Обмін закрито 🤝", $"Поставте собі {swap.ProposerDate:dd.MM} «{swap.ProposerShiftName}»."),
                _ => ("Swap done 🤝", $"Place {swap.ProposerDate:dd.MM} “{swap.ProposerShiftName}” on your calendar."),
            },
            "/dashboard",
            ct);

        return ToDto(swap, userId, await NamesAsync(teamId, ct));
    }

    /// <summary>The target says no, or the proposer takes it back — same row, different word.</summary>
    public async Task<SwapDto> WithdrawAsync(int userId, int teamId, int swapId, CancellationToken ct)
    {
        var team = await MemberAsync(teamId, userId, ct);

        var swap = await Pending(teamId, swapId, ct);

        if (swap.TargetUserId != userId && swap.ProposerUserId != userId)
            throw new ForbiddenException("That swap is not yours.", ErrorCodes.SwapForeign);

        SwapStatus answer = swap.TargetUserId == userId ? SwapStatus.Declined : SwapStatus.Cancelled;
        DateTime now = _clock.UtcNow;

        // Only while it is still waiting. A yes landing at the same moment
        // has already emptied both calendars, and writing the no over it left
        // a swap that reads as refused with the shifts gone all the same.
        int answered = await _db.ShiftSwaps
            .Where(row => row.Id == swapId && row.Status == SwapStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Status, answer)
                    .SetProperty(row => row.RespondedAt, now),
                ct);

        if (answered == 0) throw new ConflictException(Refusal.Answered.Message, Refusal.Answered.Code);

        swap.Status = answer;
        swap.RespondedAt = now;

        // Told to the one who offered it, while they are still in the team.
        if (swap.Status == SwapStatus.Declined
            && (team.Members ?? []).Any(member => member.UserId == swap.ProposerUserId))
        {
            await _push.NotifyAsync(
                swap.ProposerUserId,
                language => language switch
                {
                    "ru" => ("Обмен отклонён", $"{swap.TargetDate:dd.MM} остаётся у них."),
                    "uk" => ("Обмін відхилено", $"{swap.TargetDate:dd.MM} лишається в них."),
                    _ => ("Swap declined", $"{swap.TargetDate:dd.MM} stays with them."),
                },
                "/schedule",
                ct);
        }

        return ToDto(swap, userId, await NamesAsync(teamId, ct));
    }

    /// <summary>Why a swap cannot go through, in the words the reply carries and the name the clients translate.</summary>
    private sealed record Refusal(string Message, string Code)
    {
        public static readonly Refusal Answered = new(
            "That swap has already been answered.", "swap.answered");

        public static readonly Refusal Worked = new(
            "That shift has already been worked, so it cannot be swapped.", "swap.worked");

        public static readonly Refusal Past = new(
            "That day has already passed, so the shift cannot be swapped.", "swap.past");

        public static readonly Refusal Gone = new(
            "That shift is no longer on the calendar, so the swap is off.", "swap.gone");
    }

    /// <summary>A placement as it stands at the moment it is asked about.</summary>
    private sealed record Standing(int Id, int DayId, int UserId, DateOnly Date, bool Worked);

    /// <summary>What stops these two placements changing hands, if anything does.</summary>
    private static Refusal? Unfit(ShiftSwap swap, Standing[] standing, Func<int, DateOnly> today)
    {
        Standing? mine = standing.FirstOrDefault(entry => entry.Id == swap.ProposerDayShiftId);
        Standing? theirs = standing.FirstOrDefault(entry => entry.Id == swap.TargetDayShiftId);

        // Taken off the calendar since, or no longer on the calendar of the
        // person who put it up.
        if (mine is null || theirs is null) return Refusal.Gone;
        if (mine.UserId != swap.ProposerUserId || theirs.UserId != swap.TargetUserId) return Refusal.Gone;

        if (mine.Worked || theirs.Worked) return Refusal.Worked;

        // Each day by its owner's own calendar: an evening that is over in
        // Kyiv is over for the person who was to work it there.
        if (mine.Date < today(mine.UserId) || theirs.Date < today(theirs.UserId)) return Refusal.Past;

        return null;
    }

    /// <summary>Calls off the offers that can no longer be agreed to: one of the two people has left the team, a day in them went by, or a shift was worked or taken off the calendar.</summary>
    private async Task CallOffAsync(ShiftSwap[] swaps, Team team, CancellationToken ct)
    {
        ShiftSwap[] waiting = swaps.Where(swap => swap.Status == SwapStatus.Pending).ToArray();

        if (waiting.Length == 0) return;

        DateTime now = _clock.UtcNow;

        var today = await TodayOfAsync(
            waiting.SelectMany(swap => new[] { swap.ProposerUserId, swap.TargetUserId }).Distinct().ToArray(),
            now,
            ct);

        Standing[] standing = await StandingAsync(
            waiting
                .SelectMany(swap => new[] { swap.ProposerDayShiftId, swap.TargetDayShiftId })
                .Where(id => id is not null)
                .Select(id => id!.Value)
                .Distinct()
                .ToArray(),
            ct);

        // The question a yes is asked, asked ahead of it: a list that still
        // held such an offer would be showing a button that can only refuse.
        HashSet<int> crew = (team.Members ?? []).Select(member => member.UserId).ToHashSet();

        // Who is in the team is only known for this one: a shift asked for
        // here can also be promised in a swap of another team the same two
        // people share.
        bool Left(ShiftSwap swap) => swap.TeamId == team.Id
            && (!crew.Contains(swap.ProposerUserId) || !crew.Contains(swap.TargetUserId));

        ShiftSwap[] over = waiting
            .Where(swap => Left(swap) || Unfit(swap, standing, today) is not null)
            .ToArray();

        if (over.Length == 0) return;

        int[] ids = over.Select(swap => swap.Id).ToArray();

        // Still conditional: an answer given at this very moment stands.
        await _db.ShiftSwaps
            .Where(swap => ids.Contains(swap.Id) && swap.Status == SwapStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(swap => swap.Status, SwapStatus.Cancelled)
                    .SetProperty(swap => swap.RespondedAt, now),
                ct);

        foreach (ShiftSwap swap in over)
        {
            swap.Status = SwapStatus.Cancelled;
            swap.RespondedAt = now;
        }
    }

    /// <summary>These placements as they stand right now; one that has left the calendar is simply not among them.</summary>
    private Task<Standing[]> StandingAsync(int[] ids, CancellationToken ct)
        => _db.DayShifts
            .AsNoTracking()
            .Where(entry => ids.Contains(entry.Id))
            .Select(entry => new Standing(
                entry.Id, entry.DayId, entry.Day!.UserId, entry.Day.Date, entry.Worked))
            .ToArrayAsync(ct);

    /// <summary>What day it is for each of these people, where they said they are.</summary>
    private async Task<Func<int, DateOnly>> TodayOfAsync(int[] users, DateTime utcNow, CancellationToken ct)
    {
        Dictionary<int, string> zones = await UserZones.OfAsync(_db, users, ct);
        DateTime now = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);

        return user => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(now, _clock.ZoneOr(zones.GetValueOrDefault(user))));
    }

    private async Task<Team> MemberAsync(int teamId, int userId, CancellationToken ct)
    {
        var team = await _db.Teams
            .Include(row => row.Members)
            .FirstOrDefaultAsync(row => row.Id == teamId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        if ((team.Members ?? []).All(member => member.UserId != userId))
            throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        return team;
    }

    private async Task<ShiftSwap> Pending(int teamId, int swapId, CancellationToken ct)
    {
        var swap = await _db.ShiftSwaps
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == swapId && row.TeamId == teamId, ct)
            ?? throw new NotFoundException("Swap does not exist.", ErrorCodes.SwapMissing);

        if (swap.Status != SwapStatus.Pending)
            throw new ConflictException(Refusal.Answered.Message, Refusal.Answered.Code);

        return swap;
    }

    /// <summary>Whether the placement is on this team's rota at all: shown to the crew, and at the place its owner bound the team to, where they bound it.</summary>
    private static bool Visible(DayShift placement, Team team, int ownerUserId)
    {
        var owner = (team.Members ?? []).FirstOrDefault(member => member.UserId == ownerUserId);

        return owner is not null
            && RotaVisibility.Allows(placement.TeamVisible, owner.PrivateByDefault)
            && TeamPlaces.Allows(owner, placement.Shift?.LocationId);
    }

    /// <summary>The one answer for a shift the caller may not name, whatever the reason.</summary>
    private static NotFoundException Missing() => new("That shift does not exist.", ErrorCodes.ShiftMissing);

    private static string? CleanNote(string? note)
    {
        var cleaned = note?.Trim();

        if (string.IsNullOrEmpty(cleaned)) return null;

        return cleaned.Length <= 200 ? cleaned : cleaned[..200];
    }

    /// <summary>Everybody a swap in this team can name, the people who have left it by the name they went by.</summary>
    private async Task<Dictionary<int, string>> NamesAsync(int teamId, CancellationToken ct)
    {
        Dictionary<int, string> names = await _db.TeamFormerMembers
            .AsNoTracking()
            .Where(former => former.TeamId == teamId)
            .ToDictionaryAsync(former => former.UserId, former => former.DisplayName, ct);

        foreach (var member in await _db.TeamMembers
                     .AsNoTracking()
                     .Where(member => member.TeamId == teamId)
                     .ToArrayAsync(ct))
        {
            names[member.UserId] = member.DisplayName;
        }

        return names;
    }

    private static SwapDto ToDto(ShiftSwap swap, int userId, Dictionary<int, string> names) => new(
        swap.Id,
        swap.ProposerUserId == userId,
        names.GetValueOrDefault(swap.ProposerUserId, ""),
        names.GetValueOrDefault(swap.TargetUserId, ""),
        swap.ProposerDate.ToString("yyyy-MM-dd"),
        swap.ProposerShiftName,
        swap.ProposerStart.ToString("HH:mm"),
        swap.ProposerEnd.ToString("HH:mm"),
        swap.TargetDate.ToString("yyyy-MM-dd"),
        swap.TargetShiftName,
        swap.TargetStart.ToString("HH:mm"),
        swap.TargetEnd.ToString("HH:mm"),
        swap.Note,
        swap.Status switch
        {
            SwapStatus.Accepted => "accepted",
            SwapStatus.Declined => "declined",
            SwapStatus.Cancelled => "cancelled",
            _ => "pending",
        },
        swap.CreatedAt.ToString("O"));
}
