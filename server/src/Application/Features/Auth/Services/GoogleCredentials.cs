using Google.Apis.Auth;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>Checks a Google ID token and says who it is about. Apart from the handlers so that a test can stand in for Google.</summary>
public interface IGoogleCredentials
{
    /// <summary>The token's claims, once its signature, issuer, expiry and audience hold. Throws <see cref="InvalidJwtException"/> when any of them does not.</summary>
    Task<GoogleJsonWebSignature.Payload> ValidateAsync(string credential, string[] audiences);
}

public sealed class GoogleCredentials : IGoogleCredentials
{
    public Task<GoogleJsonWebSignature.Payload> ValidateAsync(string credential, string[] audiences)
        => GoogleJsonWebSignature.ValidateAsync(
            credential,
            new GoogleJsonWebSignature.ValidationSettings { Audience = audiences });
}
