using System.Globalization;

namespace Shifter.Application.Features.Push;

/// <summary>What the rest of a browser's subscription may be, beside its address: the keys the browser made, the clock it lives on and the language it reads.</summary>
public static class PushSubscriptionRules
{
    /// <summary>The browser's public key: a point on P-256, written out whole, which is 65 bytes starting with 4.</summary>
    public const int PublicKeyBytes = 65;

    /// <summary>The secret the browser shares for the encryption: 16 bytes.</summary>
    public const int AuthBytes = 16;

    /// <summary>The longest zone name kept. The longest in the tz database is about thirty characters.</summary>
    public const int MaxZoneLength = 64;

    /// <summary>The languages a notification is written in.</summary>
    public static readonly IReadOnlyList<string> Languages = ["en", "ru", "uk"];

    /// <summary>Whether this is the browser's public key, as a browser writes it: unpadded base64url, the padding allowed.</summary>
    public static bool IsPublicKey(string? text)
        => Decode(text, PublicKeyBytes) is { } key && key[0] == 0x04;

    /// <summary>Whether this is the browser's shared secret, written the same way.</summary>
    public static bool IsAuth(string? text)
        => Decode(text, AuthBytes) is not null;

    /// <summary>Whether this is written the way a zone name is: «Europe/Kyiv», «Etc/GMT+3», «UTC». Letters, digits and _ + - /, and not long.</summary>
    public static bool IsZoneName(string? name)
        => !string.IsNullOrEmpty(name)
            && name.Length <= MaxZoneLength
            && name.All(letter => letter is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '+' or '-' or '/');

    /// <summary>
    /// The zone to keep for a browser: the one it named when this server has
    /// the clock of it, and otherwise the fallback. Not refused: a browser
    /// names zones by the list it was built with, Chrome still says
    /// «Europe/Kiev» and «Asia/Calcutta», «Etc/Unknown» when it cannot tell,
    /// and a server image may carry only the current names. Refusing those
    /// would leave the person without reminders at all; the fallback at worst
    /// sends them at another hour.
    /// </summary>
    public static string ZoneOr(string name, string fallback)
        => TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone.Id : fallback;

    /// <summary>Whether a notification can be written in this language.</summary>
    public static bool IsLanguage(string? language)
        => language is not null && Languages.Contains(language, StringComparer.Ordinal);

    /// <summary>The time of day as "HH:mm", or null when the text is not one.</summary>
    public static string? TimeOfDay(string? text)
    {
        // Short before parsed: a time of day is five characters, eight with seconds.
        if (string.IsNullOrEmpty(text) || text.Length > 8) return null;

        return TimeOnly.TryParseExact(text, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>The bytes of a base64url text exactly this long, or null.</summary>
    private static byte[]? Decode(string? text, int bytes)
    {
        int unpadded = (bytes * 4 + 2) / 3;
        int padded = (bytes + 2) / 3 * 4;

        if (text is null || (text.Length != unpadded && text.Length != padded)) return null;

        string body = text.TrimEnd('=');

        if (body.Length != unpadded) return null;

        foreach (char letter in body)
        {
            bool fits = letter is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

            if (!fits) return null;
        }

        string standard = body.Replace('-', '+').Replace('_', '/');

        standard += new string('=', (4 - standard.Length % 4) % 4);

        byte[] buffer = new byte[bytes];

        return Convert.TryFromBase64String(standard, buffer, out int written) && written == bytes ? buffer : null;
    }
}
