using System.Text.RegularExpressions;

using Xunit;

namespace Shifter.Tests;

/// <summary>A deploy runs the migrations and then swaps the container, in that order.</summary>
public class MigrationSafetyTests
{
    private static readonly string[] Narrowing =
        ["RenameColumn", "RenameTable", "DropColumn", "DropTable"];

    /// <summary>Already shipped, and unfixable now: a migration that has run somewhere cannot be edited.</summary>
    private static readonly HashSet<string> Shipped =
    [
        "20260815105837_SalaryPeriod.cs: RenameColumn SalaryPerWeek",
        "20260815105837_SalaryPeriod.cs: DropColumn SalaryPerDay",
        "20260815105837_SalaryPeriod.cs: DropColumn SalaryPerHour",
        "20260815105837_SalaryPeriod.cs: DropColumn SalaryPerMonth",
        "20260815121054_ExplicitDayShiftAndPayouts.cs: DropTable DayShift",
        "20260815122446_LocationsAndPayPeriods.cs: RenameTable Location",
        "20260827143456_GigListingCascade.cs: DropColumn OwnerId",
    ];

    private static string MigrationsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return Path.Combine(directory!.FullName, "server/src/Infrastructure/Persistence/Migrations");
    }

    /// <summary>Only what runs on the way up. Down is a rollback, not a deploy.</summary>
    private static string UpOf(string source)
    {
        var start = source.IndexOf("protected override void Up", StringComparison.Ordinal);
        var end = source.IndexOf("protected override void Down", StringComparison.Ordinal);

        if (start < 0) return string.Empty;

        return end > start ? source[start..end] : source[start..];
    }

    [Fact]
    public void No_migration_takes_something_away_while_the_old_release_is_still_serving()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(MigrationsDirectory(), "*.cs"))
        {
            if (file.EndsWith(".Designer.cs") || file.EndsWith("Snapshot.cs")) continue;

            var up = UpOf(File.ReadAllText(file));

            foreach (var operation in Narrowing)
            {
                foreach (Match match in Regex.Matches(up, operation + @"\(\s*name:\s*""(?<n>\w+)"""))
                {
                    var where = $"{Path.GetFileName(file)}: {operation} {match.Groups["n"].Value}";

                    if (Shipped.Contains(where)) continue;

                    offenders.Add(where);
                }
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The first migration that said how long it would wait for a lock. Every one after it says so too; the ones before it shipped without.</summary>
    private const string WaitsSince = "20261113115711";

    [Fact]
    public void Every_migration_since_the_rule_gives_up_on_a_lock_it_cannot_get()
    {
        // The release before is still serving while a migration runs. One
        // that queues for a lock on a busy table queues every request to that
        // table behind it, and on one server with no replica that is the site
        // down for as long as it waits. Five seconds and a rolled-back deploy
        // is the better failure.
        string[] checkedFiles = Directory.GetFiles(MigrationsDirectory(), "*.cs")
            .Where(file => !file.EndsWith(".Designer.cs") && !file.EndsWith("Snapshot.cs"))
            .Where(file => string.CompareOrdinal(Path.GetFileName(file), WaitsSince) >= 0)
            .ToArray();

        // Not vacuous: the migration the rule starts from is one of them.
        Assert.Contains(checkedFiles, file => Path.GetFileName(file).StartsWith(WaitsSince, StringComparison.Ordinal));

        string[] offenders = checkedFiles
            .Where(file => !UpOf(File.ReadAllText(file)).Contains("lock_timeout", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_list_of_shipped_offenders_does_not_outlive_the_migrations_on_it()
    {
        // A name left here after its migration was deleted would silence a
        // check nobody is making any more.
        var present = Directory
            .GetFiles(MigrationsDirectory(), "*.cs")
            .Select(Path.GetFileName)
            .ToHashSet();

        foreach (var entry in Shipped)
            Assert.Contains(entry.Split(':')[0], present);
    }
}
