using System.Security.Claims;
using Microsoft.Extensions.Options;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Options;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Auth.Services;

public class AuthTokenIssuer : IAuthTokenIssuer
{
    /// <summary>The claim naming the sign-in an access token belongs to.</summary>
    public const string SessionClaim = "sid";

    /// <summary>The sign-in an access token belongs to; null for one issued before tokens named it.</summary>
    public static Guid? SessionOf(ClaimsPrincipal principal)
    {
        // The bearer handler may have renamed the claim on the way in, so
        // both spellings are asked.
        string? value = principal.FindFirstValue(SessionClaim) ?? principal.FindFirstValue(ClaimTypes.Sid);

        return Guid.TryParse(value, out Guid id) ? id : null;
    }

    private readonly IJwtService _jwtService;
    private readonly ITokenCommand _tokenCommand;
    private readonly IHasher _hasher;
    private readonly TokenOptions _tokenOptions;
    private readonly IHttpContextAccessor? _httpContext;

    public AuthTokenIssuer(
        IJwtService jwtService,
        ITokenCommand tokenCommand,
        IHasher hasher,
        IOptions<TokenOptions> tokenOptions,
        IHttpContextAccessor? httpContext = null)
    {
        _jwtService = jwtService;
        _tokenCommand = tokenCommand;
        _hasher = hasher;
        _tokenOptions = tokenOptions.Value;
        _httpContext = httpContext;
    }

    public Task<AuthResponseDto> IssueAsync(int userId, string login, CancellationToken ct)
        => IssueAsync(userId, login, replacing: null, ct);

    public async Task<AuthResponseDto> IssueAsync(
        int userId,
        string login,
        JwtToken? replacing,
        CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;

        // A rotation continues the sign-in it renews; anything else starts one.
        Guid sessionId = replacing?.SessionId ?? Guid.NewGuid();

        Claim[] claims =
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, login),
            // Which sign-in this token speaks for, so that ending the sign-in
            // ends the token with it rather than when it expires.
            new Claim(SessionClaim, sessionId.ToString())
        };

        string accessToken = _jwtService.GenerateAccessToken(claims);

        // The caller receives the raw secret and the database keeps only its
        // hash. Previously the stored value and the returned value were the
        // same string, which made the hashing decorative: anyone reading the
        // token table could replay the rows against the API.
        string refreshToken = _jwtService.GenerateRefreshToken();

        DateTime accessExpires = now.AddMinutes(_tokenOptions.AccessTokenLifetimeMinutes);
        DateTime refreshExpires = now.AddDays(_tokenOptions.RefreshTokenLifetimeDays);

        // Which browser this session belongs to, for the devices list. Best
        // effort: a missing header is a missing label, nothing more.
        string? userAgent = _httpContext?.HttpContext?.Request.Headers.UserAgent.ToString();

        JwtToken stored = new JwtToken()
        {
            UserId = userId,
            SessionId = sessionId,
            Token = _hasher.Hash(refreshToken),
            ExpiresAt = refreshExpires,
            UserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent[..Math.Min(300, userAgent.Length)]
        };

        bool saved;

        try
        {
            saved = replacing is null
                ? await _tokenCommand.AddAsync(stored, ct)
                : await _tokenCommand.RotateAsync(replacing, stored, ct);
        }
        catch (Exception refused) when (AccountGone.Is(refused))
        {
            // The account went between the password check and this row.
            throw AccountGone.Refusal();
        }

        // A rotation that found its token already spent lost a race to another
        // request carrying the same token, which got the successor.
        if (!saved && replacing is not null)
            throw new UnauthorizedException("Refresh token is invalid or expired.", ErrorCodes.AuthRefresh);

        if (!saved)
            throw new ForbiddenException("Can`t add token.", ErrorCodes.AuthNotSaved);

        // Expired rows for this user are dropped on the way through, so the
        // table does not grow without bound.
        await _tokenCommand.DeleteExpiredAsync(userId, ct);

        return new AuthResponseDto(accessToken, refreshToken, accessExpires);
    }
}
