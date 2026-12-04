using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Shifter.Application.Common.Options;
using Shifter.Application.Features.Auth.Services;
using Shifter.Infrastructure;

namespace Shifter.Api.Extensions;

public static class AuthenticationExtensions
{
    /// <summary>Registers the JWT bearer scheme.</summary>
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services)
    {
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        // Bound through the options pipeline rather than read straight from
        // configuration: the key is settled in AddApplication, where an
        // environment variable or the local development fallback can replace
        // what the file says. Reading the section here meant tokens were
        // signed with one key and validated against another, and every
        // request failed with "key length is zero".
        services
            .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<TokenOptions>>((options, tokens) =>
            {
                TokenOptions tokenOptions = tokens.Value;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = tokenOptions.Issuer,

                    ValidateAudience = true,
                    ValidAudience = tokenOptions.Audience,

                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(tokenOptions.Key)),

                    // Pinning the algorithm blocks tokens signed with anything
                    // other than the HMAC-SHA256 that JwtService issues.
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],

                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                // Without these the framework answers with an empty body; the
                // client would then see a 401 that looks nothing like every
                // other error GlobalExceptionMiddleware produces.
                options.Events = new JwtBearerEvents
                {
                    // A signature and an expiry say the token was issued and
                    // is young enough; they do not say the account is still
                    // there or that its sign-in was not ended since. Asked
                    // here, once, rather than in every handler that writes.
                    OnTokenValidated = async context =>
                    {
                        if (context.Principal is not { } principal
                            || !int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out int userId))
                            return;

                        SessionState state = await context.HttpContext.RequestServices
                            .GetRequiredService<SessionGate>()
                            .CheckAsync(
                                userId,
                                AuthTokenIssuer.SessionOf(principal),
                                context.HttpContext.RequestServices,
                                // Two lookups by key: not worth abandoning
                                // halfway, and a caller who hung up mid-check
                                // is not an error worth a log line.
                                CancellationToken.None);

                        if (state == SessionState.Live) return;

                        context.Fail(new SessionRefusedException(state));
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();

                        // The same words and code GET /account gives for an
                        // account that is gone, so a client already reading
                        // that answer reads this one too.
                        if (context.AuthenticateFailure is SessionRefusedException { State: SessionState.AccountGone })
                        {
                            await WriteProblemAsync(
                                context.HttpContext,
                                StatusCodes.Status401Unauthorized,
                                "Unauthorized",
                                "This account no longer exists.");

                            return;
                        }

                        await WriteProblemAsync(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            "Unauthorized",
                            "A valid access token is required.");
                    },
                    OnForbidden = context => WriteProblemAsync(
                        context.HttpContext,
                        StatusCodes.Status403Forbidden,
                        "Forbidden",
                        "You are not allowed to access this resource.")
                };
            });

        services.AddAuthorization();

        return services;
    }

    /// <summary>Why a well-signed token was turned away.</summary>
    private sealed class SessionRefusedException(SessionState state)
        : Exception(state == SessionState.AccountGone ? "The account is gone." : "The session was ended.")
    {
        public SessionState State { get; } = state;
    }

    private static Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string error,
        string message)
    {
        context.Response.StatusCode = statusCode;

        return context.Response.WriteAsJsonAsync(new
        {
            status = statusCode,
            error,
            message
        });
    }
}
