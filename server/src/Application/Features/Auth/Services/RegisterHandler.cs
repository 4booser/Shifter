using MediatR;

using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account.Services;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Auth.Services;

public class RegisterHandler : IRequestHandler<RegisterDto, AuthResponseDto>
{
    /// <summary>The code a taken login is refused with, for the client to say in its own language under the field.</summary>
    public const string LoginTaken = "auth.login_taken";

    private readonly IAuthTokenIssuer _issuer;
    private readonly IUserCommand _userCommand;
    private readonly IUserQuery _userQuery;
    private readonly ILogger<RegisterHandler> _logger;

    public RegisterHandler(
        IAuthTokenIssuer issuer,
        IUserCommand userCommand,
        IUserQuery userQuery,
        ILogger<RegisterHandler> logger,
        Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext? db = null)
    {
        _issuer = issuer;
        _userCommand = userCommand;
        _userQuery = userQuery;
        _logger = logger;
        _db = db;
    }

    private readonly Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext? _db;
    
    public async Task<AuthResponseDto> Handle(RegisterDto request, CancellationToken ct)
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
}