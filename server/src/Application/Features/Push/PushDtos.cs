using System.Text.Json.Serialization;

namespace Shifter.Application.Features.Push;

/// <summary>What the browser sends when it turns notifications on.</summary>
public sealed class PushSubscribeDto
{
    [JsonPropertyName("endpoint")] public required string Endpoint { get; set; }
    [JsonPropertyName("p256dh")] public required string P256dh { get; set; }
    [JsonPropertyName("auth")] public required string Auth { get; set; }
    [JsonPropertyName("time_zone")] public required string TimeZone { get; set; }
    [JsonPropertyName("language")] public required string Language { get; set; }
    [JsonPropertyName("notify_tomorrow")] public bool NotifyTomorrow { get; set; }
    [JsonPropertyName("notify_unclosed")] public bool NotifyUnclosed { get; set; }
    [JsonPropertyName("notify_payday")] public bool NotifyPayday { get; set; }
    [JsonPropertyName("notify_digest")] public bool NotifyDigest { get; set; }
    [JsonPropertyName("notify_overtime")] public bool NotifyOvertime { get; set; }
    /// <summary>"HH:mm" on this device's clock.</summary>
    [JsonPropertyName("notify_at")] public required string NotifyAt { get; set; }
}

public sealed class PushUnsubscribeDto
{
    [JsonPropertyName("endpoint")] public required string Endpoint { get; set; }
}

/// <summary>A browser asking whether the server still sends to it.</summary>
public sealed class PushCheckDto
{
    [JsonPropertyName("endpoint")] public required string Endpoint { get; set; }
}

/// <summary>Whether the server still has this browser's subscription under the account asking.</summary>
public sealed record PushCheckAnswer([property: JsonPropertyName("kept")] bool Kept);

/// <summary>A phone registering its push address, and whatever of its settings changed.</summary>
public record DeviceTokenDto(
    string? token,
    string? platform,
    string? language,
    /// <summary>Where the phone is, so an evening nudge arrives in the evening.</summary>
    string? time_zone = null,
    /// <summary>"HH:mm" the evening nudge is wanted at, on that clock.</summary>
    string? notify_at = null,
    /// <summary>Null leaves the setting alone; the app sends only what changed.</summary>
    bool? notify_tomorrow = null,
    bool? notify_payday = null,
    bool? notify_unclosed = null,
    /// <summary>The installation's own secret, made once and kept in the phone's secure store. Absent from an app older than it.</summary>
    string? install_secret = null);

public record ForgetDeviceDto(string? token);

/// <summary>What the phone is currently set to, so a screen can draw it.</summary>
public record DeviceSettingsDto(
    string time_zone,
    string notify_at,
    bool notify_tomorrow,
    bool notify_payday,
    bool notify_unclosed);
