using System.Net;
using System.Reflection;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The API's own description of itself: served in development, and the same one the clients' types are generated from.</summary>
[Collection("api")]
public sealed class OpenApiOverHttpTests(Api api)
{
    private const string Document = "/swagger/v1/swagger.json";

    [Fact]
    public async Task The_document_is_served_and_names_every_controller()
    {
        var response = await api.CreateClient().GetAsync(Document);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        // The upload that once took the whole document down, and the roster's
        // cells, which the clients write most.
        Assert.True(paths.TryGetProperty("/shifter/v1/import/csv/preview", out _));
        Assert.True(paths.TryGetProperty("/shifter/v1/rosters/{id}/cells", out _));

        var tags = paths.EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .SelectMany(operation => operation.Value.GetProperty("tags").EnumerateArray())
            .Select(tag => tag.GetString())
            .ToHashSet();

        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsPublic: true } && typeof(ControllerBase).IsAssignableFrom(type))
            // A resource cut out of a larger controller keeps the tag the clients were generated under.
            .SelectMany(type => type.GetCustomAttribute<TagsAttribute>()?.Tags ?? [type.Name[..^"Controller".Length]])
            .ToList();

        Assert.NotEmpty(controllers);
        Assert.All(controllers, controller => Assert.Contains(controller, tags));
    }

    /// <summary>
    /// Answers that come in two shapes under one status name both, so the clients' types have the second: a right
    /// password with a second factor on answers a ticket rather than tokens, a year without a tax profile answers
    /// only that, somebody without a seeker's card gets an empty object, the day page's blocks come with the facts
    /// when asked, and a lost password answers the reset token in development.
    /// </summary>
    [Theory]
    [InlineData("/shifter/v1/auth/user/login", "post", "200", "AuthResponseDto", "TwoFactorChallengeDto")]
    [InlineData("/shifter/v1/tax/{year}", "get", "200", "TaxReadingDto", "NoTaxProfileDto")]
    [InlineData("/shifter/v1/gigs/seeker", "get", "200", "SeekerDto", "NoSeekerDto")]
    [InlineData("/shifter/v1/brief/blocks", "get", "200", null, "BriefPageDto")]
    [InlineData("/shifter/v1/auth/password/forgot", "post", "202", "ForgotAnswerDto", "DevResetTokenDto")]
    public async Task An_answer_in_two_shapes_is_described_with_both(
        string path, string method, string status, string? usual, string other)
    {
        using var document = JsonDocument.Parse(await api.CreateClient().GetStringAsync(Document));
        var schema = document.RootElement
            .GetProperty("paths").GetProperty(path)
            .GetProperty(method).GetProperty("responses").GetProperty(status)
            .GetProperty("content").GetProperty("application/json").GetProperty("schema");

        var answers = schema.GetProperty("oneOf").EnumerateArray().ToArray();

        Assert.Equal(2, answers.Length);
        // The blocks alone are a list of them, not a schema of their own.
        if (usual is not null) Assert.Equal($"#/components/schemas/{usual}", answers[0].GetProperty("$ref").GetString());
        else Assert.Equal("array", answers[0].GetProperty("type").GetString());
        Assert.Equal($"#/components/schemas/{other}", answers[1].GetProperty("$ref").GetString());
        Assert.True(document.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty(other, out _));
    }

    /// <summary>shared/api/openapi.json is written by scripts/openapi.sh from the compiled server, not from this host. Each route the host serves is one the committed document has, so a change to the routes that skipped the script fails here as well as in that script's own check.</summary>
    [Fact]
    public async Task The_committed_document_has_the_routes_the_application_serves()
    {
        var served = Operations(JsonDocument.Parse(await api.CreateClient().GetStringAsync(Document)));
        var committed = Operations(JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(Repository(), "shared", "api", "openapi.json"))));

        Assert.Equal(served, committed);
    }

    private static SortedSet<string> Operations(JsonDocument document) =>
        new(document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => $"{operation.Name} {path.Name}")),
            StringComparer.Ordinal);

    private static string Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Shifter.sln"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("No Shifter.sln above the test binaries.");
    }
}
