using MediatR;
using Microsoft.AspNetCore.Http;
using Shifter.Application.Common.Http;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Auth.Services;

public class LoginHandler : IRequestHandler<LoginDto, AuthResponseDto>
{
    private readonly IAuthTokenIssuer _issuer;
    private readonly IUserQuery _userQuery;
    private readonly LoginThrottle _throttle;
    private readonly ILogger<LoginHandler> _logger;
    private readonly IPasswordCheck _passwords;
    private readonly TrustedDevice? _devices;
    private readonly IHttpContextAccessor? _http;

    public LoginHandler(
        IAuthTokenIssuer issuer,
        IUserQuery userQuery,
        LoginThrottle throttle,
        ILogger<LoginHandler> logger,
        IPasswordCheck? passwords = null,
        TrustedDevice? devices = null,
        IHttpContextAccessor? http = null)
    {
        _issuer = issuer;
        _userQuery = userQuery;
        _throttle = throttle;
        _logger = logger;
        _passwords = passwords ?? new PasswordCheck();
        _devices = devices;
        _http = http;
    }

    public async Task<AuthResponseDto> Handle(LoginDto request, CancellationToken ct)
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
            throw new TwoFactorRequiredException(TwoFactorService.IssueTicket(user.Id));
        }

        _logger.LogInformation("User {UserId} signed in.", user.Id);

        return await _issuer.IssueAsync(user.Id, user.Login, ct);
    }
}
