using System.Text.Json;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>What a password may be, against the cases the web and the phone run too. One rule for every place a password is set, and sign-in asks less than any of them.</summary>
public class PasswordRulesTests
{
    private const string Fixture = "shared/auth/password-rules.cases.json";

    private static readonly Lazy<JsonElement> Cases = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), Fixture))).RootElement.Clone());

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    private static JsonElement Case(string name)
        => Cases.Value.GetProperty("cases").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == name);

    /// <summary>A password the way the cases write one: each part a text and how many times it repeats.</summary>
    private static string Password(JsonElement entry)
        => string.Concat(entry.GetProperty("parts").EnumerateArray()
            .Select(part => string.Concat(Enumerable.Repeat(part[0].GetString()!, part[1].GetInt32()))));

    public static TheoryData<string> SharedCases
        => [.. Cases.Value.GetProperty("cases").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!)];

    // ==== The shared cases ====

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void A_password_is_judged_as_the_shared_cases_say(string name)
    {
        var entry = Case(name);

        Assert.Equal(entry.GetProperty("expect").GetString(), PasswordRules.Problem(Password(entry)));
    }

    [Fact]
    public void The_bounds_are_the_ones_the_clients_read()
    {
        Assert.Equal(PasswordRules.MinLength, Cases.Value.GetProperty("min_length").GetInt32());
        Assert.Equal(PasswordRules.MaxBytes, Cases.Value.GetProperty("max_bytes").GetInt32());
    }

    [Fact]
    public void The_fixture_is_where_all_three_look()
    {
        Assert.True(
            File.Exists(Path.Combine(RepositoryRoot(), Fixture)),
            $"{Fixture} is gone, and the theory above would quietly run nothing.");

        var expected = Cases.Value.GetProperty("cases").EnumerateArray()
            .Select(entry => entry.GetProperty("expect").GetString())
            .ToArray();

        // Each answer the rule can give is asked for at least once.
        Assert.Contains(expected, answer => answer is null);
        Assert.Contains(expected, answer => answer == "short");
        Assert.Contains(expected, answer => answer == "long");
    }

    // ==== Setting a password ====

    [Fact]
    public void A_password_that_may_be_set_passes_in_silence()
    {
        PasswordRules.Validate("Мой новый пароль 2026!");
        PasswordRules.Validate(new string('a', PasswordRules.MaxBytes));
        PasswordRules.Validate(new string('я', PasswordRules.MaxBytes / 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1234567")]
    public void A_short_one_is_refused_under_a_code_the_clients_have_words_for(string? password)
    {
        var refusal = Assert.Throws<ValidationException>(() => PasswordRules.Validate(password));

        Assert.Equal("auth.password.short", refusal.Code);
        Assert.Contains(PasswordRules.MinLength.ToString(), refusal.Message);
    }

    [Fact]
    public void A_long_one_is_refused_under_a_code_of_its_own()
    {
        var refusal = Assert.Throws<ValidationException>(
            () => PasswordRules.Validate(new string('a', PasswordRules.MaxBytes + 1)));

        Assert.Equal("auth.password.long", refusal.Code);
        Assert.Contains(PasswordRules.MaxBytes.ToString(), refusal.Message);
    }

    [Fact]
    public void The_whole_of_a_password_that_may_be_set_is_what_gets_checked()
    {
        // The reason for the upper bound: the hash reads this many bytes and
        // no more, so two passwords that differ only past them would be one.
        string longest = new string('a', PasswordRules.MaxBytes - 1) + "b";
        string differs = new string('a', PasswordRules.MaxBytes - 1) + "c";

        Assert.Null(PasswordRules.Problem(longest));

        string hash = BCrypt.Net.BCrypt.HashPassword(longest, workFactor: 4);

        Assert.True(BCrypt.Net.BCrypt.Verify(longest, hash));
        Assert.False(BCrypt.Net.BCrypt.Verify(differs, hash));

        // One byte further and the hash can no longer tell them apart.
        Assert.True(BCrypt.Net.BCrypt.Verify(longest + "x", BCrypt.Net.BCrypt.HashPassword(longest + "y", workFactor: 4)));
        Assert.Equal("long", PasswordRules.Problem(longest + "x"));
    }

    // ==== Signing in ====

    [Fact]
    public void Sign_in_compares_every_password_that_may_be_set()
    {
        foreach (var entry in Cases.Value.GetProperty("cases").EnumerateArray())
        {
            string password = Password(entry);

            if (PasswordRules.Problem(password) is null)
                Assert.True(PasswordRules.CanSignInWith(password), entry.GetProperty("name").GetString());
        }
    }

    [Theory]
    // What a reset and a change took before there was one rule: any alphabet,
    // any punctuation, any length from eight up.
    [InlineData("Мой новый пароль 2026!")]
    [InlineData("Xk3p-Zq9w_Lm4t!Rv7y@Nb2s")]
    [InlineData("pass word")]
    [InlineData("        ")]
    [InlineData("пароль")]
    [InlineData("a")]
    public void Sign_in_compares_a_password_set_under_an_older_rule(string password)
    {
        Assert.True(PasswordRules.CanSignInWith(password));
    }

    [Fact]
    public void Sign_in_compares_a_password_longer_than_any_that_can_be_set_now()
    {
        string old = new string('я', 200);

        Assert.Equal("long", PasswordRules.Problem(old));
        Assert.True(PasswordRules.CanSignInWith(old));
        Assert.True(PasswordRules.CanSignInWith(new string('a', PasswordRules.MaxSignInLength)));

        // A password that fits the bound on setting is at most that many
        // characters, so this is the line that keeps sign-in the wider door.
        Assert.True(PasswordRules.MaxSignInLength >= PasswordRules.MaxBytes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Sign_in_does_not_compare_nothing(string? password)
    {
        Assert.False(PasswordRules.CanSignInWith(password));
    }

    [Fact]
    public void Sign_in_does_not_compare_a_text_of_unreasonable_length()
    {
        Assert.False(PasswordRules.CanSignInWith(new string('a', PasswordRules.MaxSignInLength + 1)));
    }
}
