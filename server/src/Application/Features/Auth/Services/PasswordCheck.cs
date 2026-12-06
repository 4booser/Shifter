using System.Security.Cryptography;
using System.Text;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>Compares a typed password with a stored hash.</summary>
public interface IPasswordCheck
{
    /// <summary>Whether the password is the one hashed. With no hash to compare, the comparison is still made against one the same cost, and fails.</summary>
    bool Matches(string password, string? hash);
}

public sealed class PasswordCheck : IPasswordCheck
{
    /// <summary>
    /// What a login that does not exist, or an account that only signs in
    /// with Google, is compared against. Made the way every real hash here is
    /// made, so that it costs the same to check: a refusal that came back
    /// fifty times faster for a missing login would answer the question the
    /// shared message is there to keep unanswered.
    /// </summary>
    public static readonly string Absent =
        BCrypt.Net.BCrypt.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)));

    public bool Matches(string password, string? hash)
    {
        if (string.IsNullOrEmpty(hash))
        {
            // As many comparisons as a real hash would have cost.
            foreach (string form in Forms(password)) BCrypt.Net.BCrypt.Verify(form, Absent);

            return false;
        }

        return Verify(password, hash);
    }

    /// <summary>The hash a password is set with: of its composed form, whatever form it was typed in.</summary>
    public static string Hash(string password)
        => BCrypt.Net.BCrypt.HashPassword(PasswordRules.Normal(password));

    /// <summary>Whether a typed password is the one hashed, in whichever form it was set.</summary>
    public static bool Verify(string password, string hash)
        => Forms(password).Any(form => BCrypt.Net.BCrypt.Verify(form, hash));

    /// <summary>
    /// The forms a typed password is compared in. Composed first, which is how
    /// every password is set now. A password set before that was hashed as it
    /// was typed then, which may be the decomposed form or neither, so those
    /// are tried as well. A password with nothing to compose or decompose,
    /// which is every one in Latin letters, is compared once.
    /// </summary>
    public static IEnumerable<string> Forms(string password)
    {
        string composed = PasswordRules.Normal(password);

        yield return composed;

        string decomposed;

        try
        {
            decomposed = password.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            decomposed = password;
        }

        if (decomposed != composed) yield return decomposed;

        if (password != composed && password != decomposed) yield return password;
    }
}
