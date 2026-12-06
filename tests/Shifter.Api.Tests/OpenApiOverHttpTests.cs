using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The API's own description of itself, served in development.</summary>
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
            .Select(type => type.Name[..^"Controller".Length])
            .ToList();

        Assert.NotEmpty(controllers);
        Assert.All(controllers, controller => Assert.Contains(controller, tags));
    }
}
