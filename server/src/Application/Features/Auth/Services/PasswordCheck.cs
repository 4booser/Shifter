using System.Security.Cryptography;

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
            BCrypt.Net.BCrypt.Verify(password, Absent);

            return false;
        }

        return BCrypt.Net.BCrypt.Verify(password, hash);
    }
}
