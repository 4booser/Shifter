using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Options;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>
/// A mark a browser or phone is given when the right password is typed on it,
/// so that it is let in while strangers are being kept out of the same login.
/// It is a cookie the server signs: nothing is stored, it says only which
/// login it was earned for, with which password, and when. A new password
/// makes every mark earned with the old one worthless. It opens no door that
/// a wrong password closed on this device — only the one shared by every
/// address.
/// </summary>
public sealed class TrustedDevice
{
    public const string Cookie = "shifter_device";

    /// <summary>Only the request that types a password ever carries it.</summary>
    public const string CookiePath = "/shifter/v1/auth/user";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    private readonly byte[] _key;
    private readonly Func<DateTimeOffset> _now;

    public TrustedDevice(IOptions<TokenOptions> options, Func<DateTimeOffset>? now = null)
    {
        // A key of its own, derived from the signing key, so that the mark
        // and an access token can never be passed off as one another.
        _key = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(options.Value.Key),
            Encoding.UTF8.GetBytes("shifter trusted device"));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Whether this request carries a mark earned for this login with its current password and still in date.</summary>
    public bool Holds(HttpContext? context, string login, string? passwordHash)
        => context?.Request.Cookies[Cookie] is { } mark && Verify(mark, login, passwordHash);

    /// <summary>Gives the device a mark for this login, replacing any it had.</summary>
    public void Give(HttpContext? context, string login, string passwordHash)
    {
        if (context is null || context.Response.HasStarted) return;

        context.Response.Cookies.Append(Cookie, Mint(login, passwordHash), new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            MaxAge = Lifetime,
            IsEssential = true,
        });
    }

    public string Mint(string login, string passwordHash)
    {
        string issued = _now().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        return $"{issued}.{Sign(login, passwordHash, issued)}";
    }

    public bool Verify(string mark, string login, string? passwordHash)
    {
        // An account with no password has nothing to be trusted for here.
        if (string.IsNullOrEmpty(passwordHash)) return false;

        int dot = mark.IndexOf('.');

        if (dot <= 0) return false;

        string issued = mark[..dot];

        if (!long.TryParse(issued, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
            return false;

        // Past the last second a calendar can hold is no date at all.
        if (seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return false;

        TimeSpan age = _now() - DateTimeOffset.FromUnixTimeSeconds(seconds);

        if (age < TimeSpan.Zero || age > Lifetime) return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(mark[(dot + 1)..]),
            Encoding.ASCII.GetBytes(Sign(login, passwordHash, issued)));
    }

    /// <summary>Over the login exactly as the database compares it, the stored hash of the password it was earned with, and the time.</summary>
    private string Sign(string login, string passwordHash, string issued)
    {
        byte[] mac = HMACSHA256.HashData(
            _key,
            Encoding.UTF8.GetBytes($"{login}\n{passwordHash}\n{issued}"));

        return Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
