using Google.Apis.Auth;
using MediatR;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account.DTOs;
using Shifter.Application.Features.Auth.Services;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Account.Services;

/// <summary>Everything the account page can do.</summary>
public static class AccountRules
{
    public const int NameMaxLength = 60;

    public static ProfileDto ToDto(User user) => new ProfileDto(
        user.Id,
        user.Login,
        user.FirstName,
        user.LastName,
        user.PasswordHash is not null,
        user.GoogleSubject is not null,
        user.CreatedAt,
        user.MonthlyGoal,
        user.AvatarKind,
        user.AvatarData,
        user.ContactPhone,
        user.ContactTelegram,
        user.Email,
        user.RestHours,
        user.TotpEnabledAt is not null,
        user.MonthlyLetter,
        // Stored as JSON because it is a list a person edits, not a schema:
        // unreadable text reads as "no palette yet" rather than as a crash.
        ReadPresets(user.ColourPresets),
        user.DemoUntil is not null,
        user.ModelWording,
        user.PhotoReading);

    private static string[] ReadPresets(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return [];

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string[]>(stored) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    public static string RequireName(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ValidationException($"{field} is empty.", ErrorCodes.FieldRequired);

        if (value.Trim().Length > NameMaxLength)
            throw new ValidationException($"{field} must be at most {NameMaxLength} characters.", ErrorCodes.FieldTooLong);

        return value.Trim();
    }

    /// <summary>
    /// The names an account is signed up with: the first one required, a blank
    /// surname stored as nothing, both trimmed and held to the profile's length.
    /// The web and the phone carry the same rule in shared/auth/signup-names.ts,
    /// and all three are held to shared/auth/signup-names.cases.json.
    /// </summary>
    public static (string First, string? Last) SignUpNames(string? first, string? last)
        => (RequireName(first, "First name"),
            string.IsNullOrWhiteSpace(last) ? null : RequireName(last, "Last name"));
}

public class GetProfileHandler : IRequestHandler<GetProfileDto, ProfileDto>
{
    private readonly IUserQuery _users;

    public GetProfileHandler(IUserQuery users) => _users = users;

    public async Task<ProfileDto> Handle(GetProfileDto request, CancellationToken ct)
    {
        User user = await _users.GetByIdAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        return AccountRules.ToDto(user);
    }
}

public class UpdateProfileHandler : IRequestHandler<UpdateProfileDto, ProfileDto>
{
    private readonly IUserQuery _users;
    private readonly IUserCommand _command;

    public UpdateProfileHandler(IUserQuery users, IUserCommand command)
    {
        _users = users;
        _command = command;
    }

    public async Task<ProfileDto> Handle(UpdateProfileDto request, CancellationToken ct)
    {
        User user = await _users.GetForUpdateAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        user.FirstName = AccountRules.RequireName(request.first_name, "First name");
        user.LastName = string.IsNullOrWhiteSpace(request.last_name)
            ? null
            : AccountRules.RequireName(request.last_name, "Last name");

        await _command.SaveAsync(ct);

        return AccountRules.ToDto(user);
    }
}

public class ChangePasswordHandler : IRequestHandler<ChangePasswordDto, ProfileDto>
{
    private readonly IUserQuery _users;
    private readonly IUserCommand _command;
    private readonly ITokenCommand _tokens;
    private readonly Auth.Services.LoginThrottle _throttle;
    private readonly Telegram.TelegramAccess _telegram;
    private readonly ILogger<ChangePasswordHandler> _logger;

    public ChangePasswordHandler(
        IUserQuery users,
        IUserCommand command,
        ITokenCommand tokens,
        Auth.Services.LoginThrottle throttle,
        Telegram.TelegramAccess telegram,
        ILogger<ChangePasswordHandler> logger)
    {
        _users = users;
        _command = command;
        _tokens = tokens;
        _throttle = throttle;
        _telegram = telegram;
        _logger = logger;
    }

    public async Task<ProfileDto> Handle(ChangePasswordDto request, CancellationToken ct)
    {
        User user = await _users.GetForUpdateAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        PasswordRules.Validate(request.new_password);

        // An account that already has a password must prove it knows the old
        // one: a stolen access token should not be enough to take the account.
        // And the proof is counted — otherwise this check is a quiet oracle
        // for guessing the current password from behind that stolen token.
        if (user.PasswordHash is not null)
        {
            _throttle.EnsureOpen($"pw:{user.Id}");

            if (string.IsNullOrEmpty(request.current_password)
                || !PasswordCheck.Verify(request.current_password, user.PasswordHash))
            {
                _throttle.RecordFailure($"pw:{user.Id}");
                throw new UnauthorizedException("Current password is wrong.", "auth.current");
            }

            _throttle.Reset($"pw:{user.Id}");
        }

        user.PasswordHash = PasswordCheck.Hash(request.new_password);

        await _command.SaveAsync(ct);

        // Changing a password is what people do when they think someone else
        // is in the account, so every other session goes with it, access
        // tokens included. The one making the change stays: it has just
        // proved the password, and the page that did it says the other
        // devices were signed out, not this one. A token too old to name its
        // sign-in cannot be told apart from the rest and goes with them.
        int revoked = request.SessionId is Guid current
            ? await _tokens.RevokeAllExceptAsync(user.Id, current, ct)
            : await _tokens.RevokeAllAsync(user.Id, ct);

        // The bot's chat goes with the other devices. Nothing here tells
        // whether that chat is the person's own, and binding it again takes
        // one fresh code from the account page, which this session can get.
        await _telegram.EndAsync(user.Id, ct);

        // The marks devices earned with the old password stop counting by
        // themselves; the addresses it was typed at are forgotten here.
        _throttle.ForgetAddresses(user.Login);

        _logger.LogInformation(
            "User {UserId} changed their password; {Count} sessions revoked.",
            user.Id,
            revoked);

        return AccountRules.ToDto(user);
    }
}

public class UnlinkGoogleHandler : IRequestHandler<UnlinkGoogleDto, ProfileDto>
{
    private readonly IUserQuery _users;
    private readonly IUserCommand _command;

    public UnlinkGoogleHandler(IUserQuery users, IUserCommand command)
    {
        _users = users;
        _command = command;
    }

    public async Task<ProfileDto> Handle(UnlinkGoogleDto request, CancellationToken ct)
    {
        User user = await _users.GetForUpdateAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        if (user.GoogleSubject is null)
            throw new ValidationException("This account is not linked to Google.");

        // Unlinking without a password would leave no way back in at all.
        if (user.PasswordHash is null)
            throw new ConflictException("Set a password before unlinking Google.");

        user.GoogleSubject = null;

        await _command.SaveAsync(ct);

        return AccountRules.ToDto(user);
    }
}

public class LinkGoogleHandler : IRequestHandler<LinkGoogleDto, ProfileDto>
{
    private readonly IUserQuery _users;
    private readonly IUserCommand _command;
    private readonly IConfiguration _configuration;
    private readonly IGoogleCredentials _google;
    private readonly ILogger<LinkGoogleHandler> _logger;

    public LinkGoogleHandler(
        IUserQuery users,
        IUserCommand command,
        IConfiguration configuration,
        IGoogleCredentials google,
        ILogger<LinkGoogleHandler> logger)
    {
        _users = users;
        _command = command;
        _configuration = configuration;
        _google = google;
        _logger = logger;
    }

    public async Task<ProfileDto> Handle(LinkGoogleDto request, CancellationToken ct)
    {
        User user = await _users.GetForUpdateAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        GoogleJsonWebSignature.Payload payload =
            await GoogleSignInHandler.VerifyAsync(request.credential, _configuration, _google);

        // Already linked to this very account: saying so is friendlier than an
        // error about a conflict with itself.
        if (user.GoogleSubject == payload.Subject) return AccountRules.ToDto(user);

        if (user.GoogleSubject is not null)
            throw new ConflictException("This account is already linked to a Google account.");

        // The Google account may belong to a different Shifter user. Linking it
        // anyway would give two accounts one way in, and the sign-in lookup
        // would then pick whichever the index returned first.
        User? taken = await _users.GetByGoogleSubjectAsync(payload.Subject, ct);

        if (taken is not null)
            throw new ConflictException("That Google account is already used by another account.");

        user.GoogleSubject = payload.Subject;

        await _command.SaveAsync(ct);

        _logger.LogInformation("User {UserId} linked a Google account.", user.Id);

        return AccountRules.ToDto(user);
    }
}

public class DeleteAccountHandler : IRequestHandler<DeleteAccountDto, Unit>
{
    private readonly IUserQuery _users;
    private readonly IUserCommand _command;
    private readonly ITokenCommand _tokens;
    private readonly Auth.Services.LoginThrottle _throttle;
    private readonly Shifter.Infrastructure.SessionGate _gate;
    private readonly Telegram.TelegramLinkCodes _codes;
    private readonly ILogger<DeleteAccountHandler> _logger;

    public DeleteAccountHandler(
        IUserQuery users,
        IUserCommand command,
        ITokenCommand tokens,
        Auth.Services.LoginThrottle throttle,
        Shifter.Infrastructure.SessionGate gate,
        Telegram.TelegramLinkCodes codes,
        ILogger<DeleteAccountHandler> logger)
    {
        _codes = codes;
        _users = users;
        _command = command;
        _tokens = tokens;
        _throttle = throttle;
        _gate = gate;
        _logger = logger;
    }

    public async Task<Unit> Handle(DeleteAccountDto request, CancellationToken ct)
    {
        User user = await _users.GetForUpdateAsync(request.UserId, ct)
            ?? throw new UnauthorizedException("This account no longer exists.", ErrorCodes.AuthNoAccount);

        // Typing the login out is the guard against a mis-click; the password,
        // where there is one, is the guard against someone else's mis-click.
        if (!string.Equals(request.confirm_login, user.Login, StringComparison.Ordinal))
            throw new ValidationException("Type your login exactly to confirm.");

        // The same counted door as the password change: this check is the
        // third place a stolen token could quietly try passwords against.
        if (user.PasswordHash is not null)
        {
            _throttle.EnsureOpen($"pw:{user.Id}");

            if (string.IsNullOrEmpty(request.password)
                || !PasswordCheck.Verify(request.password, user.PasswordHash))
            {
                _throttle.RecordFailure($"pw:{user.Id}");
                throw new UnauthorizedException("Password is wrong.", "auth.current");
            }
        }

        // Sessions first: if the delete fails the account is at least locked,
        // and if it succeeds there is nothing left for a token to reach.
        // Deleted rather than revoked: a spent row still says which device
        // signed in when, and the account is meant to leave nothing behind.
        await _tokens.DeleteAllAsync(user.Id, ct);
        await _command.DeleteAsync(user, ct);

        // Told once more now the row is gone: a request that asked about
        // this account between the two steps could have been told it exists.
        _gate.ForgetUser(user.Id);

        // The chat went with the account row; a code not yet sent goes now,
        // or it would bind a chat to an account that is no longer there.
        _codes.Forget(user.Id);

        _logger.LogInformation("User {UserId} deleted their account.", user.Id);

        return Unit.Value;
    }
}
