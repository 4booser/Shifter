using System.Text.Json;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>The names an account is signed up with, against the cases the web and the phone run too: a first name is required, a surname is not.</summary>
public class SignUpNamesTests
{
    private const string Fixture = "shared/auth/signup-names.cases.json";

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

    /// <summary>A name the way the cases write one: parts, each a text and how many times it repeats, or null for a field not sent.</summary>
    private static string? Name(JsonElement parts)
        => parts.ValueKind == JsonValueKind.Null
            ? null
            : string.Concat(parts.EnumerateArray()
                .Select(part => string.Concat(Enumerable.Repeat(part[0].GetString()!, part[1].GetInt32()))));

    /// <summary>The refusal in the words the cases use, read off the sentence the server sends.</summary>
    private static string Problem(ValidationException refusal) => refusal.Message switch
    {
        "First name is empty." => "first-missing",
        var message when message.StartsWith("First name must be at most") => "first-long",
        var message when message.StartsWith("Last name must be at most") => "last-long",
        var message => message,
    };

    public static TheoryData<string> SharedCases
        => [.. Cases.Value.GetProperty("cases").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void Names_are_judged_as_the_shared_cases_say(string name)
    {
        var entry = Case(name);
        var first = Name(entry.GetProperty("first"));
        var last = Name(entry.GetProperty("last"));
        var expect = entry.GetProperty("expect");

        if (expect.ValueKind != JsonValueKind.Null)
        {
            var refusal = Assert.Throws<ValidationException>(() => AccountRules.SignUpNames(first, last));

            Assert.Equal(expect.GetString(), Problem(refusal));

            return;
        }

        var (firstName, lastName) = AccountRules.SignUpNames(first, last);

        if (entry.TryGetProperty("first_name", out var heldFirst))
            Assert.Equal(heldFirst.GetString(), firstName);

        if (entry.TryGetProperty("last_name", out var heldLast))
            Assert.Equal(heldLast.ValueKind == JsonValueKind.Null ? null : heldLast.GetString(), lastName);
    }

    [Fact]
    public void The_bound_is_the_one_the_clients_read()
    {
        Assert.Equal(AccountRules.NameMaxLength, Cases.Value.GetProperty("max_length").GetInt32());
    }
}
