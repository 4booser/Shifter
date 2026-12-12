using System.Security.Cryptography;
using MediatR;

using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Teams.Services;

public static class TeamRules
{
    public const int NameMaxLength = 60;
    public const int MaxMembers = 60;

    /// <summary>
    /// What anything agreed with somebody is refused with once they are no
    /// longer in the team, whether it was a swap or an offer to cover: one
    /// sentence, and one name for the clients to translate it by.
    /// </summary>
    public const string LeftMessage = "That person has left the team.";

    public const string LeftCode = "team.left";

    /// <summary>
    /// What a hand-over is refused with when somebody else got to the team
    /// first: the owner changed, or the person it was going to left. Nothing
    /// was written; reading the team again shows how it stands.
    /// </summary>
    public const string ChangedMessage = "The team changed in the meantime. Look again and try once more.";

    public const string ChangedCode = "team.changed";

    /// <summary>
    /// Where a push about one team's rota opens: that team's, not whichever
    /// the reader last looked at. Somebody in two teams sees the offers of
    /// the one picked, and would otherwise land on the other and find nothing.
    /// A client from before the parameter opens the rota as it always did.
    /// </summary>
    public static string ScheduleOf(int teamId) => $"/schedule?team={teamId}";

    /// <summary>How long a code lets people in. Long enough to reach everybody it was meant for through a chat; short enough that a code left lying in one stops working on its own.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromDays(7);

    /// <summary>How many may wait at the door at once: as many as the team could take.</summary>
    public const int MaxWaiting = MaxMembers;

    public static DateTime CodeExpiresAt(Team team) => team.InviteCodeIssuedAt + CodeLifetime;

    /// <summary>The owner and the managers: the people who let somebody in where a team asks for that.</summary>
    public static bool LetsIn(Team team, int userId)
        => team.OwnerUserId == userId
           || (team.Members ?? []).Any(member => member.UserId == userId && member.IsManager);

    /// <summary>The colours a crew is drawn in, in the order they are handed out.</summary>
    public static readonly string[] MemberColours =
    [
        "#6366F1", "#D97706", "#0891B2", "#DB2777", "#65A30D", "#A855F7", "#059669",
    ];

    /// <summary>The first colour nobody in the team is using, so a crew of four is four obviously different colours rather…</summary>
    public static string NextColour(Team team)
    {
        HashSet<string> taken = (team.Members ?? [])
            .Select(member => member.Colour)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return MemberColours.FirstOrDefault(colour => !taken.Contains(colour))
            ?? MemberColours[(team.Members?.Count ?? 0) % MemberColours.Length];
    }

    /// <summary>Six-digit hex only.</summary>
    public static string RequireColour(string? value)
    {
        string colour = (value ?? string.Empty).Trim();

        bool valid = colour.Length == 7
            && colour[0] == '#'
            && colour[1..].All(Uri.IsHexDigit);

        if (!valid) throw new ValidationException("Colour must be a hex value like #6366F1.", ErrorCodes.ColourFormat);

        return colour.ToUpperInvariant();
    }

    /// <summary>Six characters from an alphabet with no 0/O or 1/I/L in it: the code gets read aloud across a bar, and those…</summary>
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string NewCode()
    {
        char[] code = new char[6];

        for (int index = 0; index < code.Length; index += 1)
            code[index] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];

        return new string(code);
    }

    public static string RequireName(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ValidationException($"{field} is empty.", ErrorCodes.FieldRequired);

        if (value.Trim().Length > NameMaxLength)
            throw new ValidationException($"{field} must be at most {NameMaxLength} characters.", ErrorCodes.FieldTooLong);

        return value.Trim();
    }

    /// <param name="waiting">How many are waiting to be let in, where the caller is somebody who lets them.</param>
    public static TeamDto ToDto(Team team, int userId, int? waiting = null)
    {
        bool owner = team.OwnerUserId == userId;

        return new TeamDto(
            team.Id,
            team.Name,
            owner,
            team.Members?.Count ?? 0,
            // Handing the code to every member would make removing someone
            // pointless: they could walk straight back in. Removing somebody
            // issues a new one for the same reason.
            owner ? team.InviteCode : null,
            owner ? CodeExpiresAt(team) : null,
            owner ? team.JoinApproval : null,
            // Null where the count was not looked up, rather than a nought
            // that reads as nobody waiting.
            LetsIn(team, userId) ? waiting : null);
    }
}

public class ListTeamsHandler : IRequestHandler<ListTeamsDto, TeamDto[]>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext? _db;

    // Optional the way the rota's is: a unit test on a fake repository simply
    // sees nobody waiting.
    public ListTeamsHandler(ITeamRepository teams, ShifterDbContext? db = null)
    {
        _teams = teams;
        _db = db;
    }

    public async Task<TeamDto[]> Handle(ListTeamsDto request, CancellationToken ct)
    {
        Team[] teams = await _teams.GetForUserAsync(request.UserId, ct);

        int[] letting = teams
            .Where(team => TeamRules.LetsIn(team, request.UserId))
            .Select(team => team.Id)
            .ToArray();

        Dictionary<int, int> waiting = _db is null || letting.Length == 0
            ? []
            : await _db.TeamJoinRequests
                .AsNoTracking()
                .Where(row => letting.Contains(row.TeamId))
                .GroupBy(row => row.TeamId)
                .Select(group => new { group.Key, Count = group.Count() })
                .ToDictionaryAsync(group => group.Key, group => group.Count, ct);

        return teams
            .Select(team => TeamRules.ToDto(team, request.UserId, waiting.GetValueOrDefault(team.Id)))
            .ToArray();
    }
}

public class CreateTeamHandler : IRequestHandler<CreateTeamDto, TeamDto>
{
    private readonly ITeamRepository _teams;
    private readonly IUserQuery _users;
    private readonly AppClock _clock;

    public CreateTeamHandler(ITeamRepository teams, IUserQuery users, AppClock clock)
    {
        _teams = teams;
        _users = users;
        _clock = clock;
    }

    public async Task<TeamDto> Handle(CreateTeamDto request, CancellationToken ct)
    {
        User user = await _users.GetByIdAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        string code = await UniqueCodeAsync(_teams, ct);

        Team team = new Team
        {
            Name = TeamRules.RequireName(request.name, "Team name"),
            OwnerUserId = request.UserId,
            InviteCode = code,
            InviteCodeIssuedAt = _clock.UtcNow,
        };

        await _teams.AddAsync(team, ct);

        // The creator is a member as well as the owner; a rota with nobody on
        // it is not a useful starting point.
        await _teams.AddMemberAsync(
            new TeamMember
            {
                TeamId = team.Id,
                UserId = request.UserId,
                DisplayName = user.FirstName,
                Colour = TeamRules.MemberColours[0],
            },
            ct);

        // Re-read rather than append in memory: the context is tracking this
        // team, so adding the member already filled its collection, and adding
        // it a second time by hand counted everyone twice.
        Team saved = await _teams.GetForMemberAsync(team.Id, request.UserId, ct) ?? team;

        return TeamRules.ToDto(saved, request.UserId);
    }

    /// <summary>Retries on the rare collision rather than failing the request.</summary>
    internal static async Task<string> UniqueCodeAsync(ITeamRepository teams, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 10; attempt += 1)
        {
            string candidate = TeamRules.NewCode();

            if (!await teams.CodeExistsAsync(candidate, ct)) return candidate;
        }

        throw new ConflictException("Could not allocate an invite code. Try again.", ErrorCodes.TeamCodeBusy);
    }
}

public class JoinTeamHandler : IRequestHandler<JoinTeamDto, TeamDto>
{
    private readonly ITeamRepository _teams;
    private readonly IUserQuery _users;
    private readonly AppClock _clock;
    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;

    public JoinTeamHandler(
        ITeamRepository teams, IUserQuery users, AppClock clock, ShifterDbContext db, IPushNotifier push)
    {
        _teams = teams;
        _users = users;
        _clock = clock;
        _db = db;
        _push = push;
    }

    public async Task<TeamDto> Handle(JoinTeamDto request, CancellationToken ct)
    {
        string code = (request.invite_code ?? string.Empty).Trim().ToUpperInvariant();

        if (code.Length == 0) throw new ValidationException("Invite code is empty.", ErrorCodes.TeamCodeEmpty);

        Team team = await _teams.GetByCodeAsync(code, ct)
            ?? throw new NotFoundException("No team with that code.", ErrorCodes.TeamCodeUnknown);

        // A code past its week is answered exactly as one that never existed:
        // the door is the same closed door whichever it is. It is not counted
        // as a wrong guess, though: a crew trying last week's code from the
        // chat on one network must not lock out the colleague who arrives
        // with this week's.
        if (_clock.UtcNow >= TeamRules.CodeExpiresAt(team)) throw new InviteCodeExpiredException();

        if (team.Members?.Any(member => member.UserId == request.UserId) == true)
            return TeamRules.ToDto(team, request.UserId);

        if ((team.Members?.Count ?? 0) >= TeamRules.MaxMembers)
            throw new ConflictException("This team is full.", ErrorCodes.TeamFull);

        User user = await _users.GetByIdAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        string name = string.IsNullOrWhiteSpace(request.display_name)
            ? user.FirstName
            : TeamRules.RequireName(request.display_name, "Display name");

        if (team.JoinApproval) return await AskAsync(team, request.UserId, name, ct);

        // Somebody who was waiting while the team let people in by hand, and
        // came back once it no longer did, is in now: they are not also still
        // at the door, for themselves or for whoever answers it.
        await _db.TeamJoinRequests
            .Where(row => row.TeamId == team.Id && row.UserId == request.UserId)
            .ExecuteDeleteAsync(ct);

        try
        {
            await _teams.AddMemberAsync(
                new TeamMember
                {
                    TeamId = team.Id,
                    UserId = request.UserId,
                    DisplayName = name,
                    Colour = TeamRules.NextColour(team),
                },
                ct);
        }
        // The same person joining twice at the same moment, a double tap or a
        // retry: the other request is the one that landed, and joining a team
        // one is already in answers with the team. Anything else is not that,
        // and is not swallowed.
        catch (DbUpdateException error)
            when (error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Let go of the row that lost along with the team it was put in,
            // or the team read below would count the person twice.
            _db.ChangeTracker.Clear();

            return TeamRules.ToDto(
                await _teams.GetForMemberAsync(team.Id, request.UserId, ct) ?? throw error,
                request.UserId);
        }

        Team joined = await _teams.GetForMemberAsync(team.Id, request.UserId, ct) ?? team;

        return TeamRules.ToDto(joined, request.UserId);
    }

    /// <summary>Waiting at the door of a team that lets people in by hand. Asking again while already waiting changes nothing.</summary>
    private async Task<TeamDto> AskAsync(Team team, int userId, string name, CancellationToken ct)
    {
        // Nothing of the team but its name until somebody lets them in, its
        // size included.
        TeamDto waiting = new(team.Id, team.Name, false, 0, null, pending: true);

        if (await _db.TeamJoinRequests.AnyAsync(row => row.TeamId == team.Id && row.UserId == userId, ct))
            return waiting;

        if (await _db.TeamJoinRequests.CountAsync(row => row.TeamId == team.Id, ct) >= TeamRules.MaxWaiting)
            throw new ConflictException("Too many people are already waiting to join this team.", ErrorCodes.TeamQueueFull);

        _db.TeamJoinRequests.Add(new TeamJoinRequest
        {
            TeamId = team.Id,
            UserId = userId,
            DisplayName = name,
            RequestedAt = _clock.UtcNow,
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same person asking twice at the same moment: the other
            // request is the one that landed, and it says the same thing.
            // Anything else is not that, and is not swallowed.
            if (!await _db.TeamJoinRequests
                    .AsNoTracking()
                    .AnyAsync(row => row.TeamId == team.Id && row.UserId == userId, ct))
            {
                throw;
            }

            return waiting;
        }

        // Everybody who can open the door hears that somebody is at it, and
        // under which name: the one they asked to be known by.
        int[] letting = (team.Members ?? [])
            .Where(member => TeamRules.LetsIn(team, member.UserId))
            .Select(member => member.UserId)
            .ToArray();

        foreach (int who in letting)
        {
            await _push.NotifyAsync(
                who,
                language => language switch
                {
                    "ru" => ("Просятся в команду", $"{name} хочет в «{team.Name}». Впустить или нет — решаете вы."),
                    "uk" => ("Проситься в команду", $"{name} хоче до «{team.Name}». Впустити чи ні — вирішуєте ви."),
                    _ => ("Somebody wants in", $"{name} asked to join {team.Name}. It is yours to say yes or no."),
                },
                "/team",
                ct);
        }

        return waiting;
    }
}

public class LeaveTeamHandler : IRequestHandler<LeaveTeamDto, Unit>
{
    private readonly ITeamRepository _teams;
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly IPushNotifier _push;

    public LeaveTeamHandler(ITeamRepository teams, ShifterDbContext db, AppClock clock, IPushNotifier push)
    {
        _teams = teams;
        _db = db;
        _clock = clock;
        _push = push;
    }

    public async Task<Unit> Handle(LeaveTeamDto request, CancellationToken ct)
    {
        Team? team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct);

        if (team is null)
        {
            // Somebody still waiting to be let in takes the request back the
            // same way a member leaves: there is nothing else of theirs here.
            int withdrawn = await _db.TeamJoinRequests
                .Where(row => row.TeamId == request.TeamId && row.UserId == request.UserId)
                .ExecuteDeleteAsync(ct);

            return withdrawn > 0 ? Unit.Value : throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);
        }

        TeamMember member = team.Members!.First(entry => entry.UserId == request.UserId);

        // An owner leaving hands the team on, the way closing their account
        // does: to a manager, or failing that whoever has been there longest.
        // The crew's rota, pools and history stay. Only an owner who is the
        // last one in it takes it along, and ending a team for everybody is
        // its own act, done by deleting it.
        int? heir = null;

        if (team.OwnerUserId == request.UserId)
        {
            heir = TeamSuccession.Heir(team, request.UserId)?.UserId;

            if (heir is null)
            {
                await _teams.RemoveTeamAsync(team, ct);

                return Unit.Value;
            }
        }

        await TeamDeparture.RunAsync(_teams, _db, _clock, _push, team, member, heir, ct);

        if (heir is int successor)
        {
            string name = team.Name;

            await _push.NotifyAsync(
                successor,
                language => language switch
                {
                    "ru" => ("Команда теперь ваша", $"Владелец вышел из «{name}», и команда перешла к вам."),
                    "uk" => ("Команда тепер ваша", $"Власник вийшов із «{name}», і команда перейшла до вас."),
                    _ => ("The team is yours now", $"The owner left {name}, and it has passed to you."),
                },
                "/team",
                ct);
        }

        return Unit.Value;
    }
}

/// <summary>Somebody going out of a team, by their own choice or somebody else's: what goes with them, and who is told.</summary>
public static class TeamDeparture
{
    /// <summary>Takes the member out in one write and tells the other side of every swap that was called off with it.</summary>
    public static async Task RunAsync(
        ITeamRepository teams,
        ShifterDbContext db,
        AppClock clock,
        IPushNotifier push,
        Team team,
        TeamMember member,
        int? heir,
        CancellationToken ct)
    {
        // What is behind somebody stays as the team's history and what is
        // ahead goes with them, and which is which is told by their own
        // calendar: an evening that is over in Kyiv is over for the person
        // who was to work it there.
        DateTime now = clock.UtcNow;
        Dictionary<int, string> zones = await UserZones.OfAsync(db, [member.UserId], ct);

        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(now, DateTimeKind.Utc),
            clock.ZoneOr(zones.GetValueOrDefault(member.UserId))));

        ShiftSwap[] calledOff;

        try
        {
            calledOff = await teams.RemoveMemberAsync(member, now, today, ct, heir);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The team changed hands, or the heir left, while this one was
            // leaving: the whole write rolled back, and the person tries again.
            throw new ConflictException(TeamRules.ChangedMessage, TeamRules.ChangedCode);
        }

        // Only once it is committed, and only to somebody still there to
        // read it: the other side of each swap learns it is off, rather than
        // finding the offer gone from their list with no word why.
        foreach (ShiftSwap swap in calledOff)
        {
            bool proposed = swap.ProposerUserId == member.UserId;
            int other = proposed ? swap.TargetUserId : swap.ProposerUserId;

            if ((team.Members ?? []).All(entry => entry.UserId != other)) continue;

            string who = member.DisplayName;
            DateOnly kept = proposed ? swap.TargetDate : swap.ProposerDate;

            await push.NotifyAsync(
                other,
                language => language switch
                {
                    "ru" => ("Обмен отменён", $"{who} больше не в команде. Ваша смена {kept:dd.MM} остаётся у вас."),
                    "uk" => ("Обмін скасовано", $"{who} більше не в команді. Ваша зміна {kept:dd.MM} лишається у вас."),
                    _ => ("Swap called off", $"{who} is no longer in the team. Your shift on {kept:dd.MM} stays with you."),
                },
                "/schedule",
                ct);
        }
    }
}

public class RotateCodeHandler : IRequestHandler<RotateCodeDto, TeamDto>
{
    private readonly ITeamRepository _teams;
    private readonly AppClock _clock;

    public RotateCodeHandler(ITeamRepository teams, AppClock clock)
    {
        _teams = teams;
        _clock = clock;
    }

    public async Task<TeamDto> Handle(RotateCodeDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        if (team.OwnerUserId != request.UserId)
            throw new ForbiddenException("Only the owner can change the code.", ErrorCodes.TeamOwnerOnly);

        team.InviteCode = await CreateTeamHandler.UniqueCodeAsync(_teams, ct);

        // A new code is a new week, which is how one that ran out is renewed.
        team.InviteCodeIssuedAt = _clock.UtcNow;

        await _teams.SaveAsync(ct);

        return TeamRules.ToDto(team, request.UserId);
    }
}

/// <summary>Your own membership: the name and colour the crew sees you as, and how much of yourself you show them.</summary>
public class UpdateMembershipHandler : IRequestHandler<UpdateMembershipDto, MembershipDto>
{
    private readonly ITeamRepository _teams;

    public UpdateMembershipHandler(ITeamRepository teams) => _teams = teams;

    public async Task<MembershipDto> Handle(UpdateMembershipDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        TeamMember member = team.Members!.First(entry => entry.UserId == request.UserId);

        // Absent means "leave it alone". A screen that only changes the colour
        // sends only the colour, and a stale client cannot silently reset the
        // sharing switches by omitting them.
        if (request.display_name is not null)
            member.DisplayName = TeamRules.RequireName(request.display_name, "Display name");

        if (request.colour is not null)
            member.Colour = TeamRules.RequireColour(request.colour);

        if (request.share_earnings is not null)
            member.ShareEarnings = request.share_earnings.Value;

        if (request.private_by_default is not null)
            member.PrivateByDefault = request.private_by_default.Value;

        if (request.share_gigs is not null)
            member.ShareGigs = request.share_gigs.Value;

        if (request.trainee is not null)
        {
            member.Trainee = request.trainee.Value;

            // Coming off a trial takes the date with it: a date left behind
            // would count down to something that already happened.
            if (!member.Trainee) member.TrialEndsOn = null;
        }

        if (request.trial_ends_on is DateOnly ends)
        {
            if (ends < DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-1)
                || ends > DateOnly.FromDateTime(DateTime.UtcNow).AddYears(2))
            {
                throw new ValidationException("A trial ends within a year or two, not outside them.", ErrorCodes.TeamTrialRange);
            }

            member.TrialEndsOn = ends;
        }

        await _teams.SaveAsync(ct);

        return new MembershipDto(
            member.Id,
            member.DisplayName,
            member.Colour,
            member.ShareEarnings,
            member.PrivateByDefault,
            member.Trainee,
            member.TrialEndsOn,
            member.ShareGigs,
            member.LocationId);
    }
}

/// <summary>Marking one shift shown or hidden on every rota it appears on.</summary>
public class SetShiftVisibilityHandler : IRequestHandler<SetShiftVisibilityDto, Unit>
{
    private readonly ITeamRepository _teams;

    public SetShiftVisibilityHandler(ITeamRepository teams) => _teams = teams;

    public async Task<Unit> Handle(SetShiftVisibilityDto request, CancellationToken ct)
    {
        DayShift shift = await _teams.GetOwnShiftAsync(request.DayShiftId, request.UserId, ct)
            ?? throw new NotFoundException("That shift does not exist.", ErrorCodes.ShiftMissing);

        shift.TeamVisible = request.visible;

        await _teams.SaveAsync(ct);

        return Unit.Value;
    }
}

public class GetRotaHandler : IRequestHandler<GetRotaDto, RotaDto>
{
    private const int MaxRangeDays = 120;

    private readonly ITeamRepository _teams;
    private readonly Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext? _db;

    private readonly IUserQuery? _users;

    private readonly SwapService? _swaps;

    // The context is optional the same way the audit writer is: unit tests
    // build this handler on a fake repository and simply get no outings, and
    // no swaps either.
    public GetRotaHandler(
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

    public async Task<RotaDto> Handle(GetRotaDto request, CancellationToken ct)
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
