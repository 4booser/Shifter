using MediatR;
using Microsoft.EntityFrameworkCore;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>Signing out revokes the refresh token so it cannot be traded for a new pair.</summary>
public class LogoutHandler : IRequestHandler<LogoutDto, LogoutResultDto>
{
    private readonly ITokenQuery _tokenQuery;
    private readonly ITokenCommand _tokenCommand;
    private readonly IHasher _hasher;
    private readonly ShifterDbContext _db;
    private readonly ILogger<LogoutHandler> _logger;

    public LogoutHandler(
        ITokenQuery tokenQuery,
        ITokenCommand tokenCommand,
        IHasher hasher,
        ShifterDbContext db,
        ILogger<LogoutHandler> logger)
    {
        _tokenQuery = tokenQuery;
        _tokenCommand = tokenCommand;
        _hasher = hasher;
        _db = db;
        _logger = logger;
    }

    public async Task<LogoutResultDto> Handle(LogoutDto request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.refresh_token))
            return new LogoutResultDto(0);

        JwtToken? stored = await _tokenQuery.GetByHashAsync(
            _hasher.Hash(request.refresh_token), ct);

        // An unknown or already-spent token is not an error: signing out twice,
        // or after the session lapsed, should still leave the client signed out.
        if (stored is null)
            return new LogoutResultDto(0);

        // The phone stops getting this account's reminders, the payday and its
        // sums among them, on a lock screen that is nobody's now. Only a row of
        // this account: the token proves who signed in, not whose phone it is.
        // A spent refresh token still names its account, which is enough here.
        if (!string.IsNullOrWhiteSpace(request.device_token))
        {
            await _db.DeviceTokens
                .Where(device => device.Token == request.device_token && device.UserId == stored.UserId)
                .ExecuteDeleteAsync(ct);
        }

        // The whole sign-in, whichever of its tokens was presented: a client
        // holding a copy from before its last renewal still means this one.
        int revoked = await _tokenCommand.RevokeSessionAsync(stored.UserId, stored.SessionId, ct);

        if (revoked > 0) _logger.LogInformation("User {UserId} signed out.", stored.UserId);

        return new LogoutResultDto(revoked > 0 ? 1 : 0);
    }
}

public class LogoutEverywhereHandler : IRequestHandler<LogoutEverywhereDto, LogoutResultDto>
{
    private readonly ITokenCommand _tokenCommand;
    private readonly Telegram.TelegramAccess _telegram;
    private readonly ShifterDbContext _db;
    private readonly ILogger<LogoutEverywhereHandler> _logger;

    public LogoutEverywhereHandler(
        ITokenCommand tokenCommand,
        Telegram.TelegramAccess telegram,
        ShifterDbContext db,
        ILogger<LogoutEverywhereHandler> logger)
    {
        _tokenCommand = tokenCommand;
        _telegram = telegram;
        _db = db;
        _logger = logger;
    }

    public async Task<LogoutResultDto> Handle(LogoutEverywhereDto request, CancellationToken ct)
    {
        int revoked = await _tokenCommand.RevokeAllAsync(request.UserId, ct);

        // Everywhere includes the bot's chat, which reads the account and
        // writes shifts into it like any signed-in device.
        await _telegram.EndAsync(request.UserId, ct);

        // And the reminders: a phone or a browser signed out is no place for
        // this account's shifts and paydays. Whoever signs in there again and
        // still wants them gets them back without asking: the phone registers
        // its token on every sign-in, and the web subscribes again when the
        // server no longer knows its address.
        await _db.DeviceTokens.Where(device => device.UserId == request.UserId).ExecuteDeleteAsync(ct);
        await _db.PushSubscriptions.Where(subscription => subscription.UserId == request.UserId).ExecuteDeleteAsync(ct);

        _logger.LogInformation(
            "User {UserId} signed out everywhere; {Count} sessions revoked.",
            request.UserId,
            revoked);

        return new LogoutResultDto(revoked);
    }
}
