using Microsoft.Extensions.Logging.Abstractions;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.DTOs;
using Shifter.Application.Features.Auth.Services;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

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
        var handler = new LoginHandler(
            new NoIssuer(),
            new Users(user),
            new LoginThrottle(),
            NullLogger<LoginHandler>.Instance,
            check);

        return Assert.ThrowsAsync<UnauthorizedException>(
            () => handler.Handle(new LoginDto("waiter", "Whatever1@"), CancellationToken.None));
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
}
