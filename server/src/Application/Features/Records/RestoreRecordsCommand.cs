using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Serilog;
using Serilog.Events;

using Shifter.Application.Common.Time;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Records;

/// <summary>
/// <c>dotnet Shifter.dll restore-records --email E [--apply] &lt; file.json</c>: the application with nothing
/// listening and nothing in the background, run once inside its container to put somebody's records back from a file of
/// theirs. The plan goes to standard output, problems to standard error, and the exit code says which it was.
/// </summary>
public static class RestoreRecordsCommand
{
    public const string Name = "restore-records";

    /// <summary>Done, or nothing to do.</summary>
    public const int Done = 0;

    /// <summary>Something broke on the way, the database most likely; nothing was written.</summary>
    public const int Failed = 1;

    /// <summary>The address belongs to nobody, or to more than one account; nothing was written.</summary>
    public const int NoPerson = 2;

    /// <summary>The command line or the file is not what the command reads (EX_USAGE); nothing was written.</summary>
    public const int BadInput = 64;

    public const string Usage =
        "usage: dotnet Shifter.dll restore-records (--email <address> | --login <login>) [--apply] < records.json";

    /// <summary>Whether the process was started as this command rather than as the server.</summary>
    public static bool Named(string[] args) => args.Length > 0 && args[0] == Name;

    /// <summary>
    /// Whether the process was started with a word the application does not know as a command. The server is started
    /// bare or with switches only, so a bare word is somebody meaning a command and mistyping it, and booting a second
    /// server beside the running one in answer would be the worst thing to do with it.
    /// </summary>
    public static bool Unknown(string[] args) => args.Length > 0 && !args[0].StartsWith('-') && !Named(args);

    /// <summary>
    /// The log as this command wants it: warnings and worse only, on standard error, so the plan on standard output is
    /// the plan and nothing else.
    /// </summary>
    // EF's own warnings are about how the model was scanned and are written
    // by the server at every start already; here they would only bury the
    // one line that matters.
    public static LoggerConfiguration Quiet(LoggerConfiguration configuration) => configuration
        .MinimumLevel.Warning()
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Error)
        .WriteTo.Console(standardErrorFromLevel: LogEventLevel.Verbose);

    /// <summary>Runs the command over a built host's services and says how it went as an exit code.</summary>
    public static async Task<int> RunAsync(
        IServiceProvider services,
        string[] args,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        if (!Arguments(args, out RestoreWho? who, out bool apply))
        {
            await error.WriteLineAsync(Usage);

            return BadInput;
        }

        RecordsFile file;

        try
        {
            file = RecordsFile.Read(await input.ReadToEndAsync(ct));
        }
        catch (RecordsFileException problem)
        {
            await error.WriteLineAsync("The file cannot be restored from; nothing was written.");

            foreach (string line in problem.Problems) await error.WriteLineAsync("  " + line);

            return BadInput;
        }

        using IServiceScope scope = services.CreateScope();

        var restore = new RecordsRestore(
            scope.ServiceProvider.GetRequiredService<ShifterDbContext>(),
            scope.ServiceProvider.GetRequiredService<AppClock>());

        RestoreOutcome outcome;

        try
        {
            outcome = await restore.RunAsync(who!, file, apply, ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A day the plan saw as empty was written by the person in the
            // meantime. The transaction is gone with everything in it, and
            // running again plans around that day.
            await error.WriteLineAsync("A day of the file was written by somebody else while this ran; nothing was written. Run it again.");

            return Failed;
        }

        switch (outcome.Person)
        {
            case RestorePerson.Nobody:
                await error.WriteLineAsync($"No account has that {(who!.ByLogin ? "login" : "address")}; nothing was written.");

                return NoPerson;

            case RestorePerson.SeveralPeople:
                await error.WriteLineAsync($"More than one account has that {(who!.ByLogin ? "login" : "address")}; nothing was written.");

                return NoPerson;
        }

        await output.WriteAsync(Describe(outcome.Report!));

        return Done;
    }

    private static bool Arguments(string[] args, out RestoreWho? who, out bool apply)
    {
        who = null;
        apply = false;

        for (int at = 0; at < args.Length; at++)
        {
            switch (args[at])
            {
                // One person, named one way: an address and a login that
                // disagree would leave the command guessing which was meant.
                case "--email" or "--login" when at + 1 < args.Length && who is null:
                    who = new RestoreWho(args[at + 1], ByLogin: args[at] == "--login");
                    at++;

                    break;

                case "--apply" when !apply:
                    apply = true;

                    break;

                default:
                    return false;
            }
        }

        return !string.IsNullOrWhiteSpace(who?.Value);
    }

    /// <summary>The plan or the report, as the person at the terminal reads it.</summary>
    public static string Describe(RestoreReport report)
    {
        var text = new System.Text.StringBuilder();
        string made = report.Applied ? "created" : "to create";
        int creating = report.Days.Count(day => day.Created);

        text.AppendLine(report.Applied
            ? $"Restored records of account #{report.UserId}."
            : $"Plan for account #{report.UserId}. Dry run: nothing was written.");
        text.AppendLine();
        text.AppendLine($"places     {report.Places.Found} found, {report.Places.Created} {made}");
        text.AppendLine($"templates  {report.Templates.Found} found, {report.Templates.Created} {made}");
        text.AppendLine($"sales      {report.Sales.Found} found, {report.Sales.Created} {made}");
        text.AppendLine($"days       {creating} {made}, {report.Days.Count - creating} skipped (exist)");

        if (report.Notes.Count > 0)
        {
            text.AppendLine();

            foreach (string note in report.Notes) text.AppendLine("note: " + note);
        }

        if (report.Days.Count > 0) text.AppendLine();

        foreach (RestoreDay day in report.Days)
            text.AppendLine($"{day.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}  {(day.Created ? report.Applied ? "created" : "create" : "skip (exists)")}");

        if (!report.Applied)
        {
            text.AppendLine();
            text.AppendLine("Run again with --apply to write it.");
        }

        return text.ToString();
    }
}
