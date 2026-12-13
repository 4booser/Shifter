using System.Reflection;
using System.Text.RegularExpressions;

using Shifter.Application.Common.Exceptions;

using Xunit;

namespace Shifter.Tests;

/// <summary>
/// A refusal carries a code for the clients to say it by, and the codes are one list: <see cref="ErrorCodes"/> on
/// the server and <c>shared/errors.ts</c> for the clients, whose own tests hold each code to a translation.
/// </summary>
public partial class ErrorCodesTests
{
    /// <summary>The refusals the server answers with a 4xx of its own choosing.</summary>
    private static readonly string[] Refusals =
        ["Validation", "NotFound", "Conflict", "Forbidden", "Unauthorized", "Unavailable"];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    private static string ServerSource => Path.Combine(RepositoryRoot(), "server", "src");

    private static HashSet<string> Registry()
        => typeof(ErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet();

    [GeneratedRegex(@"^  '([a-z_.]+)': ", RegexOptions.Multiline)]
    private static partial Regex SharedEntry();

    [GeneratedRegex(@"^[a-z]+(\.[a-z_]+)+$")]
    private static partial Regex CodeShape();

    [Fact]
    public void The_clients_list_is_the_servers()
    {
        var shared = SharedEntry()
            .Matches(File.ReadAllText(Path.Combine(RepositoryRoot(), "shared", "errors.ts")))
            .Select(match => match.Groups[1].Value)
            .ToArray();

        Assert.Equal(shared.Length, shared.Distinct().Count());
        Assert.Equal(Registry().Order(), shared.Order());
    }

    [Fact]
    public void Every_code_is_a_dotted_name_and_names_one_constant()
    {
        var fields = typeof(ErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral).ToArray();

        Assert.All(fields, field => Assert.Matches(CodeShape(), (string)field.GetRawConstantValue()!));
        Assert.Equal(fields.Length, Registry().Count);
    }

    /// <summary>One refusal as written: where, and the arguments its constructor was given.</summary>
    private sealed record Thrown(string File, int Line, IReadOnlyList<string> Arguments)
    {
        /// <summary>Whether a code is given: an argument after the message that is not a plain <c>null</c> and not
        /// named for something else, as <c>count: n</c> is.</summary>
        public bool HasCode => Arguments.Skip(1).Any(argument =>
            argument != "null"
            && (NamedArgument().Match(argument) is not { Success: true } named || named.Groups[1].Value == "code"));
    }

    [GeneratedRegex(@"^(\w+)\s*:(?!:)")]
    private static partial Regex NamedArgument();

    /// <summary>
    /// The team checks that refuse on a route's behalf: the team and the caller come first, then the refusal and its
    /// code, read here as if the route had thrown it itself.
    /// </summary>
    [GeneratedRegex(@"\bTeamRoles\.Require(Owner|Lead)\(")]
    private static partial Regex TeamCheck();

    private const string TeamRolesFile = "Application/Features/Teams/Services/TeamRoles.cs";

    private static IEnumerable<Thrown> RefusalsIn(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")) continue;

            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');

            foreach (var thrown in RefusalsInSource(relative, File.ReadAllText(file)))
                yield return thrown;
        }
    }

    /// <summary>
    /// A refusal made by name, with or without its namespace written out; and one made by a member typed as a
    /// refusal, whose bare <c>new(</c> names the type only through the member.
    /// </summary>
    private static readonly Regex Made = new(
        @"\bnew\s+(?:[\w.]+\.)?(?:" + string.Join('|', Refusals) + @")Exception\("
        + @"|\b(?:" + string.Join('|', Refusals) + @")Exception\??\s+\w+\s*(?:\([^()]*\))?\s*(?:=>|=)\s*new\(");

    private static IEnumerable<Thrown> RefusalsInSource(string relative, string source)
    {
        // The checks only pass on what the route gave them; the routes are counted at the call.
        if (relative != TeamRolesFile)
        {
            foreach (Match match in Made.Matches(source))
            {
                var line = source[..match.Index].Count(ch => ch == '\n') + 1;

                yield return new Thrown(relative, line, ArgumentsFrom(source, match.Index + match.Length));
            }
        }

        foreach (Match match in TeamCheck().Matches(source))
        {
            var line = source[..match.Index].Count(ch => ch == '\n') + 1;

            yield return new Thrown(relative, line, ArgumentsFrom(source, match.Index + match.Length).Skip(2).ToList());
        }
    }

    /// <summary>The scan sees a refusal however the server spells it.</summary>
    [Theory]
    [InlineData(@"throw new ValidationException(""Bare."");", false)]
    [InlineData(@"throw new Shifter.Application.Common.Exceptions.ValidationException(""Bare."");", false)]
    [InlineData(@"?? throw new Application.Common.Exceptions.NotFoundException(""Bare."", ErrorCodes.LocationMissing);", true)]
    [InlineData(@"private static NotFoundException Missing() => new(""Bare."");", false)]
    [InlineData(@"public static UnauthorizedException Refusal() => new(Message, ErrorCodes.AuthNoAccount);", true)]
    [InlineData(@"private static readonly ConflictException Taken = new(""Bare."");", false)]
    [InlineData(@"TeamRoles.RequireLead(team, me, ""Bare."");", false)]
    public void The_scan_finds_a_refusal_however_it_is_written(string source, bool coded)
    {
        var found = Assert.Single(RefusalsInSource("x.cs", source));

        Assert.Equal(coded, found.HasCode);
    }

    /// <summary>
    /// Every refusal the server words carries a code, wherever it is thrown: a refusal without one reaches a reader
    /// of Russian or Ukrainian in the server's English, and a client cannot tell it from any other.
    /// </summary>
    [Fact]
    public void Every_refusal_has_a_code()
    {
        var bare = RefusalsIn(ServerSource)
            .Where(thrown => !thrown.HasCode)
            .Select(thrown => $"{thrown.File}:{thrown.Line}")
            .ToArray();

        Assert.Empty(bare);

        // The reader still finds the refusals: a scan that matched nothing would pass as well.
        Assert.True(RefusalsIn(ServerSource).Count() > 300);
        Assert.True(File.Exists(Path.Combine(ServerSource, TeamRolesFile)), TeamRolesFile);
    }

    [Fact]
    public void A_code_written_out_in_a_refusal_is_one_of_the_list()
    {
        var registry = Registry();

        var strays = RefusalsIn(ServerSource)
            .SelectMany(thrown => thrown.Arguments.Skip(1).Select(argument => (thrown, argument: argument.Trim())))
            .Where(pair => pair.argument.StartsWith('"') && pair.argument.EndsWith('"'))
            .Select(pair => (pair.thrown, code: pair.argument[1..^1]))
            .Where(pair => CodeShape().IsMatch(pair.code) && !registry.Contains(pair.code))
            .Select(pair => $"{pair.thrown.File}:{pair.thrown.Line} {pair.code}")
            .ToArray();

        Assert.Empty(strays);
    }

    [Fact]
    public void A_code_kept_in_a_constant_of_its_own_is_one_of_the_list()
    {
        var registry = Registry();
        var constant = new Regex(@"const string (\w*Code|\w+) = ""([a-z]+(?:\.[a-z_]+)+)"";");

        var strays = Directory.EnumerateFiles(ServerSource, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.EndsWith("ErrorCodes.cs", StringComparison.Ordinal))
            .SelectMany(file => constant.Matches(File.ReadAllText(file)).Select(match => (file, code: match.Groups[2].Value)))
            .Where(pair => !registry.Contains(pair.code))
            .Select(pair => $"{Path.GetFileName(pair.file)} {pair.code}")
            .ToArray();

        Assert.Empty(strays);
    }

    /// <summary>What counts as a code: not a count, not a null, and not just any second argument.</summary>
    [Theory]
    [InlineData(new[] { "\"Gone.\"", "ErrorCodes.ShiftMissing" }, true)]
    [InlineData(new[] { "\"Gone.\"", "code: ErrorCodes.ShiftMissing" }, true)]
    [InlineData(new[] { "\"Gone.\"", "late ? ErrorCodes.A : ErrorCodes.B" }, true)]
    [InlineData(new[] { "\"Gone.\"" }, false)]
    [InlineData(new[] { "\"Gone.\"", "null" }, false)]
    [InlineData(new[] { "\"Busy.\"", "count: clashes.Count" }, false)]
    public void A_code_is_an_argument_that_names_one(string[] arguments, bool coded)
        => Assert.Equal(coded, new Thrown("x.cs", 1, arguments).HasCode);

    /// <summary>The reader itself, on the shapes the server writes its refusals in.</summary>
    [Theory]
    [InlineData(@"""Plain."");", new[] { @"""Plain.""" })]
    [InlineData(@"""Two, words."", ErrorCodes.AuthInvalid);", new[] { @"""Two, words.""", "ErrorCodes.AuthInvalid" })]
    [InlineData(@"$""At most {Max(a, b)} of {""x, y""}."", code);", new[] { @"$""At most {Max(a, b)} of {""x, y""}.""", "code" })]
    [InlineData("\n    // a comment, with a comma\n    \"Said.\", 'x', \"a\\\"b,\");", new[] { "\"Said.\"", "'x'", "\"a\\\"b,\"" })]
    [InlineData(@"$""{{not a hole, really}}"");", new[] { @"$""{{not a hole, really}}""" })]
    public void The_reader_splits_arguments_where_the_compiler_does(string source, string[] expected)
        => Assert.Equal(expected, ArgumentsFrom(source, 0));

    /// <summary>
    /// The arguments of a call whose opening bracket is just before <paramref name="at"/>, each as written, split
    /// only at the commas between them: not at those inside a string, an interpolation's hole, a nested call or a
    /// comment.
    /// </summary>
    private static List<string> ArgumentsFrom(string source, int at)
    {
        var arguments = new List<string>();
        var current = new System.Text.StringBuilder();
        var depth = 0;
        var i = at;

        while (i < source.Length)
        {
            var ch = source[i];

            if (ch == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                i = source.IndexOf('\n', i) is var end and >= 0 ? end : source.Length;

                continue;
            }

            if (ch == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i = source.IndexOf("*/", i + 2, StringComparison.Ordinal) + 2;

                continue;
            }

            if (ch == '"' || ch == '\'' || (ch == '$' && i + 1 < source.Length && source[i + 1] == '"'))
            {
                var end = SkipLiteral(source, i);

                current.Append(source, i, end - i);
                i = end;

                continue;
            }

            if (ch is '(' or '[' or '{') depth++;

            if (ch is ')' or ']' or '}')
            {
                if (depth == 0)
                {
                    if (current.ToString().Trim().Length > 0) arguments.Add(current.ToString().Trim());

                    return arguments;
                }

                depth--;
            }

            if (ch == ',' && depth == 0)
            {
                arguments.Add(current.ToString().Trim());
                current.Clear();
                i++;

                continue;
            }

            current.Append(ch);
            i++;
        }

        throw new InvalidOperationException("A call that never closes.");
    }

    /// <summary>Just past the string or character literal that starts at <paramref name="at"/>.</summary>
    private static int SkipLiteral(string source, int at)
    {
        if (source[at] == '\'')
        {
            var i = at + 1;

            while (source[i] != '\'') i += source[i] == '\\' ? 2 : 1;

            return i + 1;
        }

        var interpolated = source[at] == '$';
        var j = interpolated ? at + 2 : at + 1;

        while (true)
        {
            var ch = source[j];

            if (ch == '\\')
            {
                j += 2;

                continue;
            }

            if (ch == '"') return j + 1;

            if (interpolated && ch == '{')
            {
                if (source[j + 1] == '{')
                {
                    j += 2;

                    continue;
                }

                // A hole is code: read to its closing brace as a call is read
                // to its closing bracket.
                var depth = 0;

                j++;

                while (true)
                {
                    var inner = source[j];

                    if (inner == '"' || inner == '\'' || (inner == '$' && source[j + 1] == '"'))
                    {
                        j = SkipLiteral(source, j);

                        continue;
                    }

                    if (inner is '(' or '[' or '{') depth++;

                    if (inner is ')' or ']' or '}')
                    {
                        if (depth == 0) break;

                        depth--;
                    }

                    j++;
                }

                j++;

                continue;
            }

            j++;
        }
    }
}
