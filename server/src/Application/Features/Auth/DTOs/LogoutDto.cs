namespace Shifter.Application.Features.Auth.DTOs;

/// <summary>
/// Ends a session. A phone names its push token as well, so the reminders stop
/// with the session: by the time somebody signs out the access token may long
/// have run out, and the refresh token is the proof this call has.
/// </summary>
public record LogoutDto(string? refresh_token, string? device_token = null);

/// <summary>Ends every session the caller has, on every device.</summary>
public record LogoutEverywhereDto(int UserId);

public record LogoutResultDto(int revoked);
