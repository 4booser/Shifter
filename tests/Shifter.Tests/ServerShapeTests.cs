using System.Reflection;

using Shifter.Application.Features.Teams.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// How a feature is put together on the server, held where a reviewer would otherwise have to remember it: a
/// service the controller calls, and no mediator between them.
/// </summary>
public class ServerShapeTests
{
    private static readonly Assembly Server = typeof(TeamService).Assembly;

    [Fact]
    public void The_server_does_not_reference_a_mediator()
    {
        // MediatR from version 13 on comes under the RPL or a paid agreement, and warned so into the production
        // log on every start. It carried no pipeline here, only a second way of calling a service.
        Assert.DoesNotContain(
            Server.GetReferencedAssemblies(),
            reference => reference.Name?.StartsWith("MediatR", StringComparison.Ordinal) == true);
    }

    private static string ServerSource()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return Path.Combine(directory!.FullName, "server", "src");
    }

    private static IEnumerable<(string Path, string Text)> Sources(string folder)
        => Directory.EnumerateFiles(Path.Combine(ServerSource(), folder), "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path.GetRelativePath(ServerSource(), path).Replace('\\', '/'), File.ReadAllText(path)));

    [Fact]
    public void No_type_is_a_request_handler()
    {
        Type[] handlers = Server.GetTypes()
            .Where(type => type.GetInterfaces().Any(contract => contract.Name.StartsWith("IRequestHandler", StringComparison.Ordinal)))
            .ToArray();

        Assert.Empty(handlers);
    }

    [Fact]
    public void The_caller_is_read_off_the_token_in_one_place()
    {
        // Twenty-five controllers each had their own copy, and the copies had drifted: some refused a token
        // without the claim as unauthorised, others crashed on it with a 500.
        string[] readers = Sources("Api")
            .Where(source => source.Text.Contains("ClaimTypes.NameIdentifier", StringComparison.Ordinal))
            .Select(source => source.Path)
            .ToArray();

        Assert.Equal(["Api/Extensions/ClaimsPrincipalExtensions.cs"], readers);
    }

    [Fact]
    public void The_domain_depends_on_nothing_else_in_the_server()
    {
        string[] leaks = Sources("Domain")
            .Where(source => System.Text.RegularExpressions.Regex.IsMatch(
                source.Text, @"\bShifter\.(Application|Infrastructure|Api)\b"))
            .Select(source => source.Path)
            .ToArray();

        Assert.Empty(leaks);

        Type[] domain = Server.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Shifter.Domain", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.NotEmpty(domain);

        string[] reaching = domain
            .SelectMany(type => type
                .GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(Mentions)
                .Select(mentioned => (type, mentioned)))
            .Where(pair => pair.mentioned.Namespace is { } name
                && (name.StartsWith("Shifter.Application", StringComparison.Ordinal)
                    || name.StartsWith("Shifter.Infrastructure", StringComparison.Ordinal)
                    || name.StartsWith("Shifter.Api", StringComparison.Ordinal)))
            .Select(pair => $"{pair.type.FullName} -> {pair.mentioned.FullName}")
            .Distinct()
            .ToArray();

        Assert.Empty(reaching);
    }

    private static IEnumerable<Type> Mentions(MemberInfo member) => member switch
    {
        FieldInfo field => [field.FieldType],
        PropertyInfo property => [property.PropertyType],
        MethodInfo method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType),
        ConstructorInfo constructor => constructor.GetParameters().Select(parameter => parameter.ParameterType),
        _ => [],
    };

    /// <summary>
    /// The controllers that still reach the database themselves rather than through a service of their feature. The
    /// list only gets shorter: a controller moved onto a service comes off it, and a new one cannot go on it.
    /// </summary>
    private static readonly string[] StillOnTheContext =
    [
        "AssistantController",
        "AvatarController",
        "ConsentsController",
        "DemoController",
        "FeedController",
        "ImportController",
        "PushController",
        "SessionsController",
        "ShareController",
        "StatusController",
    ];

    [Fact]
    public void Controllers_reach_the_database_through_services()
    {
        Type[] contexts = Server.GetTypes()
            .Where(type => type.Namespace == "Shifter.Infrastructure.Persistence.DbContexts"
                && typeof(Microsoft.EntityFrameworkCore.DbContext).IsAssignableFrom(type))
            .ToArray();

        Assert.NotEmpty(contexts);

        string[] reaching = Server.GetTypes()
            .Where(type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
            .Where(type => type.GetConstructors()
                .SelectMany(constructor => constructor.GetParameters())
                .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .SelectMany(method => method.GetParameters()))
                .Any(parameter => contexts.Contains(parameter.ParameterType)))
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(StillOnTheContext, reaching);
    }

    [Fact]
    public void The_repository_seams_are_declared_in_the_application()
    {
        // Application depends on Infrastructure only for the EF contexts now, which ADR 0001 accepts; the seams the
        // money logic is tested through belong to the side that uses them.
        Type[] interfaces = Server.GetTypes()
            .Where(type => type.IsInterface && type.Namespace?.StartsWith("Shifter.Infrastructure", StringComparison.Ordinal) == true)
            .ToArray();

        Assert.Empty(interfaces);
    }
}
