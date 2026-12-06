using System.Text;
using Shifter.Application.Common.Exceptions;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>What a password may be. Registration, a reset and a change all ask here, so none of them can accept a password that sign-in then turns away. Both clients read the TypeScript copy, shared/auth/password-rules.ts, and all three are held to shared/auth/password-rules.cases.json.</summary>
public static class PasswordRules
{
    public const int MinLength = 8;

    /// <summary>BCrypt reads the first 72 bytes of a password and silently ignores the rest, so anything longer would be accepted and then only partly checked. Bytes, because that is what it counts: 72 Latin letters, or 36 Cyrillic ones.</summary>
    public const int MaxBytes = 72;

    /// <summary>The longest password sign-in will compare. Far above anything that can be set now, on purpose: a reset and a change once took a password of any length and any alphabet, and the people who set one still sign in with it.</summary>
    public const int MaxSignInLength = 1024;

    /// <summary>
    /// The one form a password is kept in: composed, NFC. The same letter can
    /// arrive as one character or as a letter and a mark after it, depending
    /// on the keyboard and the system, and the two used to be two different
    /// passwords. Text with half a surrogate pair in it has no normal form and
    /// is kept as it came.
    /// </summary>
    public static string Normal(string password)
    {
        try
        {
            return password.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return password;
        }
    }

    /// <summary>Names the bound a password breaks — "short" or "long", the same words the shared cases use — or null when it may be set. Judged in the form it is kept in.</summary>
    public static string? Problem(string? password)
    {
        if (password is not null) password = Normal(password);

        if (password is null || password.Length < MinLength) return "short";

        return Encoding.UTF8.GetByteCount(password) > MaxBytes ? "long" : null;
    }

    /// <summary>Refuses a password that may not be set, in words and under a code a client has its own sentence for.</summary>
    public static void Validate(string? password)
    {
        switch (Problem(password))
        {
            case "short":
                throw new ValidationException(
                    $"The password must be at least {MinLength} characters.", "auth.password.short");

            case "long":
                throw new ValidationException(
                    $"The password is too long: at most {MaxBytes} Latin letters or {MaxBytes / 2} Cyrillic ones.",
                    "auth.password.long");
        }
    }

    /// <summary>Whether sign-in compares this password at all. Nothing about what it is made of: that was decided when it was set, and by rules that have changed since.</summary>
    public static bool CanSignInWith(string? password)
        => !string.IsNullOrEmpty(password) && password.Length <= MaxSignInLength;
}
