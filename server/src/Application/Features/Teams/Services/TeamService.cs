using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Teams.DTOs;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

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
    public static bool LetsIn(Team team, int userId) => TeamRoles.Leads(team, userId);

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
        bool owner = TeamRoles.Owns(team, userId);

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

/// <summary>Being in a team: the teams you are in, starting one, joining and leaving, its code, and how you appear on its rota.</summary>
public class TeamService
{
    private readonly ITeamRepository _teams;
    private readonly IUserQuery _users;
    private readonly AppClock _clock;
    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;

    public TeamService(
        ITeamRepository teams, IUserQuery users, AppClock clock, ShifterDbContext db, IPushNotifier push)
    {
        _teams = teams;
        _users = users;
        _clock = clock;
        _db = db;
        _push = push;
    }

    public async Task<TeamDto[]> ListAsync(ListTeamsDto request, CancellationToken ct)
    {
        Team[] teams = await _teams.GetForUserAsync(request.UserId, ct);

        int[] letting = teams
            .Where(team => TeamRules.LetsIn(team, request.UserId))
            .Select(team => team.Id)
            .ToArray();

        Dictionary<int, int> waiting = letting.Length == 0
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

    public async Task<TeamDto> CreateAsync(CreateTeamDto request, CancellationToken ct)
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

    public async Task<TeamDto> JoinAsync(JoinTeamDto request, CancellationToken ct)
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

    public async Task LeaveAsync(LeaveTeamDto request, CancellationToken ct)
    {
        Team? team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct);

        if (team is null)
        {
            // Somebody still waiting to be let in takes the request back the
            // same way a member leaves: there is nothing else of theirs here.
            int withdrawn = await _db.TeamJoinRequests
                .Where(row => row.TeamId == request.TeamId && row.UserId == request.UserId)
                .ExecuteDeleteAsync(ct);

            if (withdrawn > 0) return;

            throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);
        }

        TeamMember member = team.Members!.First(entry => entry.UserId == request.UserId);

        // An owner leaving hands the team on, the way closing their account
        // does: to a manager, or failing that whoever has been there longest.
        // The crew's rota, pools and history stay. Only an owner who is the
        // last one in it takes it along, and ending a team for everybody is
        // its own act, done by deleting it.
        int? heir = null;

        if (TeamRoles.Owns(team, request.UserId))
        {
            heir = TeamSuccession.Heir(team, request.UserId)?.UserId;

            if (heir is null)
            {
                await _teams.RemoveTeamAsync(team, ct);

                return;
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
    }

    public async Task<TeamDto> RotateCodeAsync(RotateCodeDto request, CancellationToken ct)
    {
        Team team = await _teams.GetForMemberAsync(request.TeamId, request.UserId, ct)
            ?? throw new NotFoundException("Team does not exist.", ErrorCodes.TeamMissing);

        TeamRoles.RequireOwner(team, request.UserId, "Only the owner can change the code.", ErrorCodes.TeamOwnerOnly);

        team.InviteCode = await UniqueCodeAsync(_teams, ct);

        // A new code is a new week, which is how one that ran out is renewed.
        team.InviteCodeIssuedAt = _clock.UtcNow;

        await _teams.SaveAsync(ct);

        return TeamRules.ToDto(team, request.UserId);
    }

    /// <summary>Your own membership: the name and colour the crew sees you as, and how much of yourself you show them.</summary>
    public async Task<MembershipDto> UpdateMembershipAsync(UpdateMembershipDto request, CancellationToken ct)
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

    /// <summary>Marking one shift shown or hidden on every rota it appears on.</summary>
    public async Task SetShiftVisibilityAsync(SetShiftVisibilityDto request, CancellationToken ct)
    {
        DayShift shift = await _teams.GetOwnShiftAsync(request.DayShiftId, request.UserId, ct)
            ?? throw new NotFoundException("That shift does not exist.", ErrorCodes.ShiftMissing);

        shift.TeamVisible = request.visible;

        await _teams.SaveAsync(ct);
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
