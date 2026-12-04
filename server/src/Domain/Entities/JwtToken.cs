using System.ComponentModel.DataAnnotations;

namespace Shifter.Domain.Entities;

public sealed class JwtToken
{
    [Key]
    public int Id { get; set; }
    public required int UserId { get; set; }

    /// <summary>The sign-in this row belongs to. Every rotation hands it on to the next row, so it names one device for as long as that device stays signed in, and access tokens carry it so that ending this sign-in ends them too.</summary>
    public Guid SessionId { get; set; } = Guid.NewGuid();

    /// <summary>Hash of the value handed to the client; the raw token is never stored.</summary>
    public required string Token { get; set; }

    /// <summary>The browser's own description of itself at sign-in, so the sessions list can say "Chrome on a Mac, since…</summary>
    public string? UserAgent { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddDays(7);

    /// <summary>Set when the token is spent by a refresh, or when the user signs out.</summary>
    public DateTime? RevokedAt { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;

    public void Revoke(DateTime now) => RevokedAt ??= now;
}
