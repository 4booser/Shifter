using MediatR;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Auth.Services;

public class RefreshHandler : IRequestHandler<RefreshDto, AuthResponseDto>
{
    /// <summary>How long after a rotation the spent token may still turn up without being taken for a stolen one.</summary>
    public static readonly TimeSpan ReplayGrace = TimeSpan.FromSeconds(10);

    private readonly IAuthTokenIssuer _issuer;
    private readonly ITokenQuery _tokenQuery;
    private readonly ITokenCommand _tokenCommand;
    private readonly IUserQuery _userQuery;
    private readonly IHasher _hasher;
    private readonly RenewalAttempts _attempts;
    private readonly Telegram.TelegramAccess _telegram;
    private readonly ILogger<RefreshHandler> _logger;

    public RefreshHandler(
        IAuthTokenIssuer issuer,
        ITokenQuery tokenQuery,
        ITokenCommand tokenCommand,
        IUserQuery userQuery,
        IHasher hasher,
        RenewalAttempts attempts,
        Telegram.TelegramAccess telegram,
        ILogger<RefreshHandler> logger)
    {
        _attempts = attempts;
        _telegram = telegram;
        _issuer = issuer;
        _tokenQuery = tokenQuery;
        _tokenCommand = tokenCommand;
        _userQuery = userQuery;
        _hasher = hasher;
        _logger = logger;
    }

    public async Task<AuthResponseDto> Handle(RefreshDto request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.refresh_token))
            throw new ValidationException("Refresh token is empty.", ErrorCodes.AuthRefreshEmpty);

        string hash = _hasher.Hash(request.refresh_token);
        string? attempt = RenewalAttempts.Named(request.attempt);

        JwtToken? stored = await _tokenQuery.GetByHashAsync(hash, ct);

        // Unknown and expired get the same answer: a caller probing for valid
        // tokens learns nothing from the difference.
        if (stored is null)
        {
            _logger.LogWarning("Refresh attempted with an unknown token.");

            throw new UnauthorizedException("Refresh token is invalid or expired.", ErrorCodes.AuthRefresh);
        }

        if (stored.RevokedAt is not null)
        {
            // A second use of a token a rotation already spent means the
            // value reached someone it should not have: the legitimate
            // client has one rotation ahead of it, so every session for this
            // user is dropped and both parties are made to sign in again.
            //
            // A token spent by signing out, by "sign out everywhere" or by a
            // new password has no successor. The device presenting it was
            // signed out and has not caught up yet; that is no theft, and
            // answering it by ending every other sign-in would throw out the
            // very device that just changed the password.
            //
            // A token turning up within a few seconds of its own rotation is
            // most likely a request that left together with the one that
            // spent it, from another tab or a retry, and arrived second. It
            // gets 401 and ends nothing, so the pair the first one got stays
            // good. Presented later than that it is a replay as before,
            // unless it comes with the attempt that spent it: then it is the
            // client offering it a second time after no answer, however long
            // the network held that offer.
            bool rotated = await _tokenQuery.WasRotatedAsync(stored, ct);

            if (rotated && _attempts.SpentBy(hash, attempt))
            {
                // A warning, like the grace below: whoever got there first
                // with the same attempt holds the pair.
                _logger.LogWarning(
                    "Refresh for user {UserId} came in again from the attempt that renewed it.",
                    stored.UserId);
            }
            else if (rotated && stored.RevokedAt > DateTime.UtcNow - ReplayGrace)
            {
                // A warning all the same: the same answer would be given to
                // a stolen copy that got there first, and then the one shut
                // out is the owner.
                _logger.LogWarning(
                    "Refresh for user {UserId} came in just after the same token was renewed.",
                    stored.UserId);
            }
            else if (rotated)
            {
                int killed = await _tokenCommand.RevokeAllAsync(stored.UserId, ct);

                // A token that leaked could have bound a chat as well, and
                // the chat would outlive every session ended here.
                await _telegram.EndAsync(stored.UserId, ct);

                _logger.LogWarning(
                    "Refresh token replayed for user {UserId}; revoked {Count} sessions.",
                    stored.UserId,
                    killed);
            }
            else
            {
                _logger.LogInformation("Refresh attempted with a token of an ended session.");
            }

            throw new UnauthorizedException("Refresh token is invalid or expired.", ErrorCodes.AuthRefresh);
        }

        if (stored.ExpiresAt <= DateTime.UtcNow)
        {
            _logger.LogWarning("Refresh attempted with an expired token.");

            throw new UnauthorizedException("Refresh token is invalid or expired.", ErrorCodes.AuthRefresh);
        }

        User? user = await _userQuery.GetByIdAsync(stored.UserId, ct);

        if (user is null)
            throw new UnauthorizedException("Refresh token is invalid or expired.", ErrorCodes.AuthRefresh);

        // Rotation: the presented token is spent as the new one is stored, so
        // a stolen copy stops working the moment the real client refreshes.
        // The sign-in carries on under the same id, and access tokens issued
        // before this renewal keep working until their own expiry.
        //
        // Requests that arrive together with one token can all read it as
        // live, and only one of them spends it. The others get 401 and nothing
        // more, like those that read it just after it was spent.
        AuthResponseDto renewed;

        try
        {
            // Not cancelled with the request. A phone that gave up waiting
            // drops this one and offers the token again, and the drop can
            // reach here after the rotation is in: stopped then, the token
            // would be spent with no attempt on record, and the second offer
            // read as a stolen token.
            renewed = await _issuer.IssueAsync(user.Id, user.Login, stored, CancellationToken.None);
        }
        catch (UnauthorizedException)
        {
            _logger.LogInformation("Refresh for user {UserId} lost to a simultaneous one with the same token.", user.Id);

            throw;
        }

        if (attempt is not null) _attempts.Spent(hash, attempt);

        _logger.LogInformation("User {UserId} refreshed their session.", user.Id);

        return renewed;
    }
}
