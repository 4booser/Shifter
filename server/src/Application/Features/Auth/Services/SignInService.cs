using Google.Apis.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Http;
using Shifter.Application.Features.Account.Services;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>The doors into an account: a password, a new account, or Google, which creates the account on first contact.</summary>
public class SignInService
{
    /// <summary>The code a taken login is refused with, for the client to say in its own language under the field.</summary>
    public const string LoginTaken = "auth.login_taken";

    private readonly IAuthTokenIssuer _issuer;
    private readonly IUserQuery _userQuery;
    private readonly IUserCommand _userCommand;
    private readonly LoginThrottle _throttle;
    private readonly IConfiguration _configuration;
    private readonly IGoogleCredentials _google;
    private readonly ILogger<SignInService> _logger;
    private readonly IPasswordCheck _passwords;
    private readonly TrustedDevice? _devices;
    private readonly IHttpContextAccessor? _http;
    private readonly ShifterDbContext? _db;

    public SignInService(
        IAuthTokenIssuer issuer,
        IUserQuery userQuery,
        IUserCommand userCommand,
        LoginThrottle throttle,
        IConfiguration configuration,
        IGoogleCredentials google,
        ILogger<SignInService> logger,
        IPasswordCheck? passwords = null,
        TrustedDevice? devices = null,
        IHttpContextAccessor? http = null,
        ShifterDbContext? db = null)
    {
        _issuer = issuer;
        _userQuery = userQuery;
        _userCommand = userCommand;
        _throttle = throttle;
        _configuration = configuration;
        _google = google;
        _logger = logger;
        _passwords = passwords ?? new PasswordCheck();
        _devices = devices;
        _http = http;
        _db = db;
    }

    public async Task<AuthResponseDto> LoginAsync(LoginDto request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.login) || string.IsNullOrEmpty(request.password))
            throw new ValidationException("Login or password is empty.", ErrorCodes.AuthEmpty);
        
        const string AlowedChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@._-";

        if (request.login.Length < 4 || request.login.Length > 20)
            throw new ValidationException("Login length must be between 4 and 20 characters.", ErrorCodes.AuthLoginLength);
        
        if (request.login.Any(c => !AlowedChars.Contains(c)))
            throw new ValidationException("Login must contain only letters, numbers and special characters.", ErrorCodes.AuthLoginChars);
        
        // Whether it can be compared, and nothing about what it is made of.
        // What a password may be is asked where one is set; asking again here
        // locked out everybody whose password a reset or a change had accepted
        // and this door then would not look at.
        if (!PasswordRules.CanSignInWith(request.password))
            throw new ValidationException("The password is too long.", ErrorCodes.AuthPasswordLong);

        HttpContext? http = _http?.HttpContext;
        string address = http is null ? "unknown" : ClientAddress.Of(http);

        User? user = await _userQuery.GetByLoginAsync(request.login, ct);

        // Before the password is even looked at: a shut door answers 429 to
        // the right password too, or it is not a door. Shut for this address,
        // or for strangers while the login is being guessed at from many.
        // Looking the account up first says nothing: a missing one answers
        // exactly as a shut or a wrong one does.
        _throttle.EnsureOpen(
            request.login,
            address,
            _devices?.Holds(http, request.login, user?.PasswordHash) == true);
        
        // One message for both failures: telling them apart would let a caller
        // enumerate which logins exist. A Google-only account has no hash to
        // verify against; the same answer as a wrong password, so nothing is
        // revealed about which it was. Nor by the time it takes: the check is
        // made in every case, against a stand-in where there is no hash.
        if (!_passwords.Matches(request.password, user?.PasswordHash) || user is null)
        {
            _logger.LogWarning("Failed sign-in attempt for login {Login}.", request.login);
            _throttle.RecordFailure(request.login, address);
            throw new UnauthorizedException("Invalid login or password.", "auth.invalid");
        }

        // The password held: the knocking was this person after all, and
        // this device and address are theirs.
        _throttle.Succeeded(request.login, address);
        _devices?.Give(http, request.login, user.PasswordHash!);

        // The second factor stands between the password and tokens.
        if (TwoFactorService.Required(user))
        {
            _logger.LogInformation("User {UserId} passed the password, awaiting the second factor.", user.Id);
            throw new TwoFactorRequiredException(await TwoFactorService.IssueTicketAsync(
                _db ?? throw new InvalidOperationException("The second factor needs the database."), user.Id, ct));
        }

        _logger.LogInformation("User {UserId} signed in.", user.Id);

        return await _issuer.IssueAsync(user.Id, user.Login, ct);
    }

    public async Task<AuthResponseDto> RegisterAsync(RegisterDto request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.login) || string.IsNullOrEmpty(request.password))
            throw new ValidationException("Login or password is empty.", ErrorCodes.AuthEmpty);
        
        // Only the first name is required, as wherever else an account gets a
        // name (Google sign-in, the profile form): a blank surname is stored as
        // nothing rather than refused.
        var (firstName, lastName) = AccountRules.SignUpNames(request.first_name, request.last_name);
        
        const string AlowedChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@._-";

        if (request.login.Length < 4 || request.login.Length > 20)
            throw new ValidationException("Login length must be between 4 and 20 characters.", ErrorCodes.AuthLoginLength);
        
        if (request.login.Any(c => !AlowedChars.Contains(c)))
            throw new ValidationException("Login must contain only letters, numbers and special characters.", ErrorCodes.AuthLoginChars);
        
        PasswordRules.Validate(request.password);
        
        
        DateTime now = DateTime.UtcNow;
        
        User user = new User()
        {
            FirstName = firstName,
            LastName = lastName,
            Login = request.login,
            PasswordHash = PasswordCheck.Hash(request.password),
            CreatedAt = now,
            LastLogin = now
        };
        
        if (await _userQuery.GetByLoginAsync(user.Login, ct) != null)
            throw new ConflictException("User with this login already exists.", LoginTaken);
        
        // An invite link only ever adds a link between two accounts; an
        // unknown or self-referring code is dropped rather than refused,
        // because nobody should fail to sign up over a mistyped URL.
        if (_db is not null && !string.IsNullOrWhiteSpace(request.referral))
        {
            var code = request.referral.Trim().ToLowerInvariant();
            var inviter = await _db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(row => row.ReferralCode == code, ct);

            if (inviter is not null) user.InvitedByUserId = inviter.Id;
        }

        try
        {
            if (! await _userCommand.AddAsync(user, ct))
                throw new ForbiddenException("Can`t add user.", ErrorCodes.AuthNotSaved);
        }
        // Two sign-ups with one login at the same moment both find it free
        // above, and the unique index decides between them: the one that lost
        // is told what it would have been told a moment later.
        catch (DbUpdateException error)
            when (error.InnerException is Npgsql.PostgresException
            {
                SqlState: Npgsql.PostgresErrorCodes.UniqueViolation,
                ConstraintName: "IX_Users_Login",
            })
        {
            throw new ConflictException("User with this login already exists.", LoginTaken);
        }
        
        _logger.LogInformation("User {UserId} registered with login {Login}.", user.Id, user.Login);
        
        try
        {
            return await _issuer.IssueAsync(user.Id, user.Login, ct);
        }
        catch
        {
            // Without this the account exists but has no session, and signing
            // up again hits the unique login index: the person is locked out of
            // a name they cannot use or reclaim.
            await _userCommand.DeleteAsync(user, ct);

            throw;
        }
    }

    /// <summary>Checks a credential and hands back what Google says about the person.</summary>
    public static async Task<GoogleJsonWebSignature.Payload> VerifyGoogleAsync(
        string? credential,
        IConfiguration configuration,
        IGoogleCredentials google)
    {
        if (string.IsNullOrWhiteSpace(credential))
            throw new ValidationException("Google credential is empty.", ErrorCodes.AuthGoogleEmpty);

        string[] audiences = Audiences(configuration);

        try
        {
            // Verifies the signature, the issuer, the expiry and that the
            // token was minted for this application rather than someone
            // else's.
            return await google.ValidateAsync(credential, audiences);
        }
        catch (InvalidJwtException)
        {
            throw new UnauthorizedException("Google sign-in could not be verified.", ErrorCodes.AuthGoogleUnverified);
        }
    }

    /// <summary>Signs a Google user in, creating the account on first contact.</summary>
    public async Task<AuthResponseDto> GoogleAsync(GoogleSignInDto request, CancellationToken ct)
    {
        GoogleJsonWebSignature.Payload payload;

        try
        {
            payload = await VerifyGoogleAsync(request.credential, _configuration, _google);
        }
        catch (UnauthorizedException exception)
        {
            _logger.LogWarning(exception, "Rejected a Google credential.");

            throw;
        }

        User? user = await _userQuery.GetByGoogleSubjectAsync(payload.Subject, ct);

        if (user is not null)
        {
            _logger.LogInformation("User {UserId} signed in with Google.", user.Id);

            return await _issuer.IssueAsync(user.Id, user.Login, ct);
        }

        // Names can be absent from a Google profile, so the client asks for them
        // and sends them along on the second attempt.
        string first = Pick(request.first_name, payload.GivenName);
        string last = Pick(request.last_name, payload.FamilyName);

        if (string.IsNullOrWhiteSpace(first))
            throw new ValidationException("First name is required.", ErrorCodes.AuthFirstName);

        DateTime now = DateTime.UtcNow;

        User created = new User()
        {
            FirstName = first,
            LastName = string.IsNullOrWhiteSpace(last) ? null : last,
            Login = await UniqueLoginAsync(payload.Email, ct),
            PasswordHash = null,
            GoogleSubject = payload.Subject,
            CreatedAt = now,
            LastLogin = now
        };

        if (! await _userCommand.AddAsync(created, ct))
            throw new ForbiddenException("Can`t add user.", ErrorCodes.AuthNotSaved);

        _logger.LogInformation("Created user {UserId} from a Google account.", created.Id);

        try
        {
            return await _issuer.IssueAsync(created.Id, created.Login, ct);
        }
        catch
        {
            // Same compensation as password registration: an account with no
            // session is one the person cannot use or re-create.
            await _userCommand.DeleteAsync(created, ct);

            throw;
        }
    }

    /// <summary>The web client id is the switch; the phone ids widen who may present a token once it is on.</summary>
    private static string[] Audiences(IConfiguration configuration)
    {
        string? web = configuration["Google:ClientId"];

        if (string.IsNullOrWhiteSpace(web))
            throw new ForbiddenException("Google sign-in is not configured on this server.", ErrorCodes.AuthGoogleOff);

        return new[] { web, configuration["Google:IosClientId"], configuration["Google:AndroidClientId"] }
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .ToArray();
    }

    private static string Pick(string? typed, string? fromGoogle)
        => string.IsNullOrWhiteSpace(typed) ? fromGoogle?.Trim() ?? string.Empty : typed.Trim();

    /// <summary>Logins are unique and visible, so the email's local part is used as a seed and a counter is appended until it…</summary>
    private async Task<string> UniqueLoginAsync(string? email, CancellationToken ct)
    {
        const string allowed = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@._-";

        string seed = new string((email ?? "user")
            .Split('@')[0]
            .Where(allowed.Contains)
            .ToArray());

        if (seed.Length < 4) seed = $"user{seed}";
        if (seed.Length > 16) seed = seed[..16];

        string candidate = seed;

        for (int suffix = 1; suffix < 1000; suffix++)
        {
            if (await _userQuery.GetByLoginAsync(candidate, ct) is null) return candidate;

            candidate = $"{seed}{suffix}";
        }

        throw new ConflictException("Could not derive a free login.", ErrorCodes.AuthLoginNone);
    }
}
