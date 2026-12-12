using Microsoft.Extensions.Logging.Abstractions;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

using Xunit;

namespace Shifter.Tests;

/// <summary>A refused sign-in costs the same whether or not the login exists.</summary>
public class PasswordCheckTests
{
    private sealed class Spy : IPasswordCheck
    {
        public List<string?> Hashes { get; } = [];

        public bool Matches(string password, string? hash)
        {
            Hashes.Add(hash);

            return false;
        }
    }

    private sealed class Users(User? user) : IUserQuery
    {
        public Task<User?> GetByLoginAsync(string login, CancellationToken ct) => Task.FromResult(user);
        public Task<User?> GetByIdAsync(int id, CancellationToken ct) => Task.FromResult(user);
        public Task<User?> GetByGoogleSubjectAsync(string subject, CancellationToken ct) => Task.FromResult(user);
        public Task<User?> GetForUpdateAsync(int id, CancellationToken ct) => Task.FromResult(user);
        public Task<User?> GetByReferralCodeAsync(string code, CancellationToken ct) => Task.FromResult(user);
        public Task<User[]> GetDemosOverAsync(DateTime now, int take, CancellationToken ct) => Task.FromResult<User[]>([]);
        public Task<User[]> GetAwaitingLetterAsync(string month, int take, CancellationToken ct) => Task.FromResult<User[]>([]);
    }

    private sealed class NoIssuer : IAuthTokenIssuer
    {
        public Task<AuthResponseDto> IssueAsync(int userId, string login, CancellationToken ct)
            => throw new InvalidOperationException("Nobody should be signed in here.");

        public Task<AuthResponseDto> IssueAsync(int userId, string login, JwtToken? replacing, CancellationToken ct)
            => throw new InvalidOperationException("Nobody should be signed in here.");
    }

    private static Task RefuseAsync(User? user, IPasswordCheck check)
    {
        // Signing in with a password reads accounts and writes none, and never
        // asks Google: those parts of the service stay unset here.
        var service = new SignInService(
            new NoIssuer(),
            new Users(user),
            userCommand: null!,
            new LoginThrottle(),
            configuration: null!,
            google: null!,
            NullLogger<SignInService>.Instance,
            check);

        return Assert.ThrowsAsync<UnauthorizedException>(
            () => service.LoginAsync(new LoginDto("waiter", "Whatever1@"), CancellationToken.None));
    }

    [Fact]
    public async Task A_login_that_does_not_exist_is_still_checked_against_a_hash()
    {
        var spy = new Spy();

        await RefuseAsync(null, spy);

        Assert.Equal([null], spy.Hashes);
    }

    [Fact]
    public async Task An_account_that_signs_in_only_with_google_is_still_checked_against_a_hash()
    {
        var spy = new Spy();

        await RefuseAsync(new User { FirstName = "Аня", Login = "waiter", PasswordHash = null }, spy);

        Assert.Equal([null], spy.Hashes);
    }

    [Fact]
    public void With_no_hash_the_check_is_made_against_one_of_the_same_cost_and_fails()
    {
        // The cost is the second field of a bcrypt hash: "$2a$11$...".
        static string Cost(string hash) => hash.Split('$')[2];

        string real = BCrypt.Net.BCrypt.HashPassword("Whatever1@");

        Assert.Equal(Cost(real), Cost(PasswordCheck.Absent));

        var check = new PasswordCheck();

        Assert.False(check.Matches("Whatever1@", null));
        Assert.False(check.Matches("Whatever1@", ""));
        Assert.True(check.Matches("Whatever1@", real));
        Assert.False(check.Matches("Whatever2@", real));
    }

    // ==== One letter, two ways to type it ====

    private const string Composed = "Пароль йод ёж";

    private static readonly string Decomposed = Composed.Normalize(System.Text.NormalizationForm.FormD);

    [Fact]
    public void A_password_is_set_in_its_composed_form_and_matches_in_either()
    {
        Assert.NotEqual(Composed, Decomposed);

        string hash = PasswordCheck.Hash(Decomposed);

        Assert.True(BCrypt.Net.BCrypt.Verify(Composed, hash));
        Assert.True(PasswordCheck.Verify(Composed, hash));
        Assert.True(PasswordCheck.Verify(Decomposed, hash));
        Assert.True(new PasswordCheck().Matches(Decomposed, hash));
    }

    [Fact]
    public void A_password_hashed_as_it_was_typed_before_matches_in_the_other_form()
    {
        Assert.True(PasswordCheck.Verify(Composed, BCrypt.Net.BCrypt.HashPassword(Decomposed)));
        Assert.True(PasswordCheck.Verify(Decomposed, BCrypt.Net.BCrypt.HashPassword(Composed)));
        Assert.False(PasswordCheck.Verify(Composed + "!", BCrypt.Net.BCrypt.HashPassword(Decomposed)));
    }

    [Fact]
    public void A_password_with_nothing_to_compose_is_compared_once_and_others_in_each_form()
    {
        Assert.Equal(["Whatever1@"], PasswordCheck.Forms("Whatever1@"));
        Assert.Equal(["Пароль"], PasswordCheck.Forms("Пароль"));
        Assert.Equal([Composed, Decomposed], PasswordCheck.Forms(Composed));
        Assert.Equal([Composed, Decomposed], PasswordCheck.Forms(Decomposed));

        // Neither form: a letter and its mark, then the same letter whole.
        string mixed = "и\u0306й";

        Assert.Equal(["йй", "и\u0306и\u0306", mixed], PasswordCheck.Forms(mixed));

        // Half a surrogate pair has no normal form, and is compared as it came.
        Assert.Equal(["ab\ud800"], PasswordCheck.Forms("ab\ud800"));
    }
}
