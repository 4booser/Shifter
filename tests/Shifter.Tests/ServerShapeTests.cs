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

        // A controller reads the caller, calls the feature's service and picks the answer; the database is the
        // service's business, so no controller takes an EF context, in its constructor or as an action's service.
        Assert.Empty(reaching);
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

    [Fact]
    public void A_class_reaches_the_database_one_way()
    {
        // The seams the money core is tested through, and the EF context: ADR 0001 lets a feature use either, and a
        // class that holds both reads one table two ways and makes the next reader learn both to follow it. What a
        // class needs from the other side it asks of a service that has it.
        string[] seams = Server.GetTypes()
            .Where(type => type.IsInterface && type.Namespace == "Shifter.Application.Common.Repositories")
            .Select(type => type.Name)
            .ToArray();

        Assert.NotEmpty(seams);

        var seam = new System.Text.RegularExpressions.Regex($@"\b({string.Join('|', seams)})\b");
        var context = new System.Text.RegularExpressions.Regex(@"\bShifterDbContext\b");

        // By the file's code, comments left out: a static helper handed both, or a background job resolving both from
        // its scope, mixes them as much as a constructor taking both does.
        string[] both = Sources("Application")
            .Concat(Sources("Api"))
            .Select(source => (source.Path, Code: string.Join('\n', source.Text
                .Split('\n')
                .Select(line => line.Contains("//", StringComparison.Ordinal) ? line[..line.IndexOf("//", StringComparison.Ordinal)] : line))))
            .Where(source => context.IsMatch(source.Code) && seam.IsMatch(source.Code))
            .Select(source => source.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(both);
    }

    /// <summary>How many routes one controller may serve before it is split by resource, the way the calendar's was.</summary>
    private const int MostActions = 15;

    [Fact]
    public void No_controller_serves_more_than_fifteen_routes()
    {
        // A route is the action's attribute, not the class it sits in, so a controller is split without the API
        // changing; past fifteen routes one class is several resources, and a reader looking for one has to page
        // past the others.
        string[] crowded = Server.GetTypes()
            .Where(type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
            .Select(type => (type.Name, Actions: type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Count(method => method.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Any())))
            .Where(controller => controller.Actions > MostActions)
            .Select(controller => $"{controller.Name}: {controller.Actions}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(crowded);
    }

    /// <summary>A controller's code with its comments left out, a line per line of the file.</summary>
    private static IEnumerable<(string Path, string[] Lines)> ControllerCode()
        => Sources("Api/Controllers").Select(source => (source.Path, source.Text
            .Split('\n')
            .Select(line => line.Contains("//", StringComparison.Ordinal) ? line[..line.IndexOf("//", StringComparison.Ordinal)] : line)
            .ToArray()));

    /// <summary>Where in a controller's code an anonymous object is built: <c>new {</c>, the brace on the same line or the next.</summary>
    private static int[] AnonymousObjects(string[] lines)
    {
        var code = string.Join('\n', lines);

        return System.Text.RegularExpressions.Regex.Matches(code, @"\bnew\s*\{")
            .Select(match => code[..match.Index].Count(c => c == '\n') + 1)
            .ToArray();
    }

    /// <summary>Actions declared without the type of their answer that still hand a value to Ok, Accepted or Json, or declare it as object.</summary>
    private static string[] UntypedAnswers(string[] lines)
    {
        var untyped = new System.Text.RegularExpressions.Regex(@"\bpublic\s+(async\s+)?(Task<)?(IActionResult|ActionResult|ActionResult<object\??>)>?\s+(\w+)\(");
        // A member of the class starts four spaces in; the action's parameters, body and expression sit deeper, and
        // its braces at four.
        var member = new System.Text.RegularExpressions.Regex(@"^( {4}[^\s{}]|\})");
        var body = new System.Text.RegularExpressions.Regex(@"\b(Ok|Accepted|Json|Created|CreatedAtAction|CreatedAtRoute|AcceptedAtAction)\(\s*[^)\s]");
        var found = new List<string>();

        for (var i = 0; i < lines.Length; i++)
        {
            var signature = untyped.Match(lines[i]);

            if (!signature.Success) continue;

            var end = i + 1;

            while (end < lines.Length && !member.IsMatch(lines[end])) end++;

            if (signature.Groups[3].Value.StartsWith("ActionResult<", StringComparison.Ordinal)
                || body.IsMatch(string.Join('\n', lines[i..end])))
            {
                found.Add($"{i + 1} {signature.Groups[4].Value}");
            }
        }

        return found.ToArray();
    }

    [Fact]
    public void No_controller_answers_with_an_anonymous_object()
    {
        // An answer built as new { … } has no name the API description can give it, so the clients' types could
        // not be generated for it and were written by hand instead. Every answer is a record.
        string[] found = ControllerCode()
            .SelectMany(source => AnonymousObjects(source.Lines).Select(line => $"{source.Path}:{line}"))
            .ToArray();

        Assert.Empty(found);
    }

    [Fact]
    public void An_action_that_answers_with_a_body_declares_its_type()
    {
        // ActionResult<T> is what puts the answer's schema into the API description; an IActionResult that hands
        // Ok a value answers JSON the description says nothing about. An action left untyped answers no body: no
        // content, a file, a redirect, or a refusal.
        string[] found = ControllerCode()
            .SelectMany(source => UntypedAnswers(source.Lines).Select(action => $"{source.Path}:{action}"))
            .ToArray();

        Assert.Empty(found);
    }

    [Fact]
    public void The_shape_checks_find_what_they_are_for()
    {
        // The usual way the controllers were written: the brace of an anonymous object on the line after Ok(new,
        // parameters over several lines with their attributes, and a collection expression in the body.
        string[] controller =
        [
            "public class ExampleController : ControllerBase",
            "{",
            "    [HttpGet(\"read\")]",
            "    public async Task<IActionResult> Read(",
            "        [FromQuery] DateOnly? date,",
            "        CancellationToken ct)",
            "    {",
            "        string[] words =",
            "        [",
            "            \"one\",",
            "        ];",
            "",
            "        return Ok(new",
            "        {",
            "            words,",
            "        });",
            "    }",
            "",
            "    [HttpDelete]",
            "    public async Task<IActionResult> Delete(CancellationToken ct)",
            "    {",
            "        return NoContent();",
            "    }",
            "",
            "    [HttpGet(\"loose\")]",
            "    public ActionResult<object> Loose() => Ok(Words.All);",
            "",
            "    [HttpGet(\"typed\")]",
            "    public async Task<ActionResult<WordsDto>> Typed(CancellationToken ct)",
            "        => Ok(new WordsDto([]));",
            "}",
        ];

        Assert.Equal([13], AnonymousObjects(controller));
        Assert.Equal(["4 Read", "26 Loose"], UntypedAnswers(controller));
    }
}
