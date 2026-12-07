using MediatR;

namespace Shifter.Application.Features.Auth.DTOs;

/// <param name="refresh_token">The refresh token to trade for a new pair.</param>
/// <param name="attempt">The client's own name for this renewal, the same on every offer of it, so that a second offer of a token the first one spent is known for one.</param>
public record RefreshDto(
    string refresh_token,
    string? attempt = null
    ) : IRequest<AuthResponseDto>;
