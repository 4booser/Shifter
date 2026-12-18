using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Features.Records;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The records restore against the real Postgres, the way an administrator runs it: by address, from a file, without
/// the person's password. Every name, sum and address here is made up.
/// </summary>
[Collection("api")]
public sealed class RestoreRecordsOverDatabaseTests(Api api)
{
    /// <summary>A file of made-up records: a place, a template on it, a position and three days.</summary>
    private const string Sample = """
        {
          "version": 1,
          "places":    [{"key": "p1", "name": "Sample Place", "currency": "UAH", "colour": "#2f6f4e"}],
          "templates": [{"key": "t1", "name": "Weekday", "place": "p1", "start": "09:00", "end": "17:30",
                         "pay": {"period": "day", "amount": 850}}],
          "sales":     [{"key": "s1", "name": "Sample Item", "price": 37.5, "percentage": 20}],
          "days":      [{"date": "2025-08-01", "shifts": [{"template": "t1", "worked": true}],
                         "tips": 150, "note": "made up", "sales": [{"item": "s1", "quantity": 7}]},
                        {"date": "2025-08-02", "shifts": [{"template": "t1", "worked": false}]},
                        {"date": "2025-08-03", "shifts": [], "tips": 70}]
        }
        """;

    private static readonly DateOnly First = new(2025, 8, 1);

    private sealed record Run(int Code, string Output, string Error);

    private sealed record Counts(int Places, int Templates, int Sales, int Days, int DayShifts, int DaySales, int Audits);

    /// <summary>An account of its own with an address of its own, as somebody who signed up and then lost their records.</summary>
    private async Task<(Api.Signed Signed, int Id, string Email)> PersonAsync(string who)
    {
        var signed = await api.SignInAsync(who);
        var email = $"{signed.Login}@example.test";
        var id = 0;

        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(row => row.Login == signed.Login);

            user.Email = email;
            id = user.Id;

            await db.SaveChangesAsync();
        });

        return (signed, id, email);
    }

    private async Task WithDbAsync(Func<ShifterDbContext, Task> work)
    {
        using var scope = api.Services.CreateScope();

        await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private async Task<Run> RunAsync(string input, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var code = await RestoreRecordsCommand.RunAsync(
            api.Services, args, new StringReader(input), output, error, TestContext.Current.CancellationToken);

        return new Run(code, output.ToString(), error.ToString());
    }

    private async Task<Counts> CountAsync(int userId)
    {
        Counts counts = null!;

        await WithDbAsync(async db => counts = new Counts(
            await db.Locations.CountAsync(row => row.UserId == userId),
            await db.Shifts.CountAsync(row => row.UserId == userId),
            await db.Sales.CountAsync(row => row.UserId == userId),
            await db.Days.CountAsync(row => row.UserId == userId),
            await db.DayShifts.CountAsync(row => row.Day!.UserId == userId),
            await db.DaySales.CountAsync(row => row.Day!.UserId == userId),
            await db.DayAudits.CountAsync(row => row.UserId == userId)));

        return counts;
    }

    private async Task<Day> DayAsync(int userId, DateOnly date)
    {
        Day day = null!;

        await WithDbAsync(async db => day = await db.Days
            .AsNoTracking()
            .Include(row => row.Shifts)
            .Include(row => row.Sales)
            .SingleAsync(row => row.UserId == userId && row.Date == date));

        return day;
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task A_dry_run_writes_nothing_and_says_what_it_would()
    {
        var (_, id, email) = await PersonAsync("restoreplan");
        var before = await CountAsync(id);

        var run = await RunAsync(Sample, "--email", email);

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Equal(before, await CountAsync(id));

        Assert.Contains("Dry run: nothing was written.", run.Output);
        Assert.Contains("places     0 found, 1 to create", run.Output);
        Assert.Contains("templates  0 found, 1 to create", run.Output);
        Assert.Contains("sales      0 found, 1 to create", run.Output);
        Assert.Contains("days       3 to create, 0 skipped (exist)", run.Output);
        Assert.Contains("2025-08-01  create", run.Output);
        Assert.Contains("--apply", run.Output);
        Assert.Equal("", run.Error);
    }

    [Fact]
    public async Task Apply_writes_the_records_as_the_app_would_and_marks_each_day_restored()
    {
        var (signed, id, email) = await PersonAsync("restoreapply");

        var run = await RunAsync(Sample, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Contains("days       3 created, 0 skipped (exist)", run.Output);
        Assert.Contains("2025-08-01  created", run.Output);
        Assert.Equal(new Counts(1, 1, 1, 3, 2, 1, 3), await CountAsync(id));

        await WithDbAsync(async db =>
        {
            var place = await db.Locations.SingleAsync(row => row.UserId == id);

            Assert.Equal(("Sample Place", "UAH", "#2F6F4E"), (place.Name, place.Currency, place.Colour));

            var template = await db.Shifts.SingleAsync(row => row.UserId == id);

            Assert.Equal(place.Id, template.LocationId);
            Assert.Equal((new TimeOnly(9, 0), new TimeOnly(17, 30)), (template.StartTime, template.EndTime));
            Assert.Equal((SalaryPeriod.Day, 850m), (template.SalaryPeriod, template.SalaryAmount));

            var position = await db.Sales.SingleAsync(row => row.UserId == id);

            Assert.Equal((37.5m, 20m), (position.Price, position.Percentage));

            // The file's keys stay in the file.
            Assert.False(await db.Locations.AnyAsync(row => row.Name == "p1"));
        });

        var worked = await DayAsync(id, First);
        var placed = Assert.Single(worked.Shifts!);

        Assert.Equal(1, worked.Version);
        Assert.Equal((150m, 0m, "made up"), (worked.Tips, worked.TipsCash, worked.Note));
        Assert.True(placed.Worked);
        Assert.Equal((new TimeOnly(9, 0), new TimeOnly(17, 30)), (placed.StartTime, placed.EndTime));
        Assert.Equal((SalaryPeriod.Day, 850m), (placed.SalaryPeriod, placed.SalaryAmount));

        var sold = Assert.Single(worked.Sales!);

        Assert.Equal((7, 37.5m, 20m), (sold.Quantity, sold.UnitPrice, sold.Percentage));

        Assert.False(Assert.Single((await DayAsync(id, First.AddDays(1))).Shifts!).Worked);
        Assert.Empty((await DayAsync(id, First.AddDays(2))).Shifts!);

        // The day's history says where the day came from, through the same
        // endpoint the day panel reads.
        var history = (await Read(await signed.Client.GetAsync($"/shifter/v1/days/{First:yyyy-MM-dd}/history")))
            .GetProperty("entries").EnumerateArray().ToArray();

        var line = Assert.Single(history);

        Assert.Equal(RecordsRestore.Source, line.GetProperty("source").GetString());
        Assert.Equal(1, line.GetProperty("worked_count").GetInt32());
        Assert.Equal(850m, line.GetProperty("earned").GetDecimal());
        Assert.Equal(150m, line.GetProperty("tips").GetDecimal());
        Assert.Equal(7, line.GetProperty("sales_units").GetInt32());

        // And the calendar prices it as any other day: a day's pay, the
        // commission of 20% on seven at 37.5, and the tips.
        var days = await Read(await signed.Client.GetAsync("/shifter/v1/days?from=2025-08-01&to=2025-08-01"));
        var priced = days.GetProperty("days").EnumerateArray().Single();

        Assert.Equal(850m + 7 * 37.5m * 20m / 100m + 150m, priced.GetProperty("earned").GetDecimal());
    }

    [Fact]
    public async Task Running_the_same_file_again_writes_nothing_more()
    {
        var (_, id, email) = await PersonAsync("restoretwice");

        Assert.Equal(RestoreRecordsCommand.Done, (await RunAsync(Sample, "--email", email, "--apply")).Code);

        var after = await CountAsync(id);
        var again = await RunAsync(Sample, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, again.Code);
        Assert.Equal(after, await CountAsync(id));
        Assert.Contains("places     1 found, 0 created", again.Output);
        Assert.Contains("templates  1 found, 0 created", again.Output);
        Assert.Contains("sales      1 found, 0 created", again.Output);
        Assert.Contains("days       0 created, 3 skipped (exist)", again.Output);
        Assert.Contains("2025-08-01  skip (exists)", again.Output);
    }

    [Fact]
    public async Task A_day_the_account_already_has_is_left_exactly_as_it_is()
    {
        var (signed, id, email) = await PersonAsync("restorekeep");

        // Written by the app, through its own save, before the restore.
        await Read(await signed.Client.PutAsJsonAsync($"/shifter/v1/days/{First:yyyy-MM-dd}", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = 42m,
            tips_cash = 2m,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "kept as it is",
        }));

        var before = await DayAsync(id, First);
        var run = await RunAsync(Sample, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Contains("2025-08-01  skip (exists)", run.Output);
        Assert.Contains("2025-08-02  created", run.Output);

        var after = await DayAsync(id, First);

        Assert.Equal(
            (before.Version, before.Tips, before.TipsCash, before.Note, before.Colour, before.Deductions),
            (after.Version, after.Tips, after.TipsCash, after.Note, after.Colour, after.Deductions));
        Assert.Empty(after.Shifts!);
        Assert.Empty(after.Sales!);

        await WithDbAsync(async db => Assert.False(await db.DayAudits.AnyAsync(
            row => row.UserId == id && row.Date == First && row.Source == RecordsRestore.Source)));
    }

    [Fact]
    public async Task What_the_account_has_is_found_by_name_in_any_case_and_used_as_it_is()
    {
        var (signed, id, email) = await PersonAsync("restorefind");

        // Made through the app, with a break rule on the place: a day placed
        // on it by the app and one placed by the restore must come out alike.
        var place = (await Read(await signed.Client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = "SAMPLE PLACE",
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 1,
            pay_anchor = (DateOnly?)null,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = 0m,
            tip_out_of_sales_percent = 0m,
            meal_deduction = 0m,
            tax_percent = 0m,
            tax_tips = false,
            holiday_percent = 0m,
            currency = "UAH",
            auto_break_after_hours = 6m,
            auto_break_minutes = 30,
        }))).GetProperty("id").GetInt32();

        var template = (await Read(await signed.Client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "weekday",
            symbol = (string?)null,
            location_id = place,
            start_time = "10:00",
            end_time = "21:00",
            salary_period = "hour",
            salary_amount = 120m,
            break_minutes = 0,
        }))).GetProperty("id").GetInt32();

        await Read(await signed.Client.PostAsJsonAsync(
            "/shifter/v1/sales", new { name = "sample item", price = 50m, percentage = 10m }));

        var byApp = First.AddDays(-1);

        await Read(await signed.Client.PutAsJsonAsync($"/shifter/v1/days/{byApp:yyyy-MM-dd}", new
        {
            shifts = new[] { new { shift_id = template, worked = true } },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        var run = await RunAsync(Sample, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Contains("places     1 found, 0 created", run.Output);
        Assert.Contains("templates  1 found, 0 created", run.Output);
        Assert.Contains("sales      1 found, 0 created", run.Output);
        // Where the account's terms differ from the file's, it is said.
        Assert.Contains("note: template", run.Output);
        Assert.Contains("note: position", run.Output);

        var counts = await CountAsync(id);

        Assert.Equal((1, 1, 1), (counts.Places, counts.Templates, counts.Sales));

        var app = Assert.Single((await DayAsync(id, byApp)).Shifts!);
        var restored = Assert.Single((await DayAsync(id, First)).Shifts!);

        // The account's template and the place's rule, exactly as the app
        // placed it the day before.
        Assert.Equal(template, restored.ShiftId);
        Assert.Equal(30, app.BreakMinutes);
        Assert.Equal(
            (app.StartTime, app.EndTime, app.BreakMinutes, app.SalaryPeriod, app.SalaryAmount, app.Worked),
            (restored.StartTime, restored.EndTime, restored.BreakMinutes, restored.SalaryPeriod, restored.SalaryAmount, restored.Worked));

        // And the position as it stands in the catalogue.
        var sold = Assert.Single((await DayAsync(id, First)).Sales!);

        Assert.Equal((50m, 10m), (sold.UnitPrice, sold.Percentage));
    }

    [Fact]
    public async Task A_person_without_an_address_in_the_profile_is_named_by_login()
    {
        var signed = await api.SignInAsync("restorelogin");
        var id = 0;

        await WithDbAsync(async db => id = await db.Users.Where(row => row.Login == signed.Login).Select(row => row.Id).SingleAsync());

        var run = await RunAsync(Sample, "--login", signed.Login.ToUpperInvariant(), "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Equal(3, (await CountAsync(id)).Days);

        // Named one way at a time.
        Assert.Equal(RestoreRecordsCommand.BadInput, (await RunAsync(Sample, "--login", signed.Login, "--email", "a@example.test")).Code);
    }

    [Fact]
    public async Task An_address_two_accounts_share_writes_to_neither()
    {
        var (_, first, email) = await PersonAsync("rsshareone");
        var (_, second, _) = await PersonAsync("rssharetwo");

        // Older rows kept the address as it was typed; the match ignores case.
        await WithDbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(row => row.Id == second);

            user.Email = email.ToUpperInvariant();

            await db.SaveChangesAsync();
        });

        var run = await RunAsync(Sample, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.NoPerson, run.Code);
        Assert.Contains("More than one account", run.Error);
        Assert.Equal(0, (await CountAsync(first)).Days);
        Assert.Equal(0, (await CountAsync(second)).Days);
    }

    [Fact]
    public async Task An_archived_template_or_position_is_not_placed_and_the_restore_still_repeats_to_nothing()
    {
        var (_, id, email) = await PersonAsync("rsarchived");

        Assert.Equal(RestoreRecordsCommand.Done, (await RunAsync(Sample, "--email", email, "--apply")).Code);

        // Retired since, the way the palette retires them.
        await WithDbAsync(async db =>
        {
            (await db.Shifts.SingleAsync(row => row.UserId == id)).ToArchive();
            (await db.Sales.SingleAsync(row => row.UserId == id)).ToArchive();

            await db.SaveChangesAsync();
        });

        var later = Sample.Replace("2025-08-0", "2025-09-0");
        var run = await RunAsync(later, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        // The place is the person's still, archived or not; the day panel
        // cannot place an archived template, so neither does the restore.
        Assert.Contains("places     1 found, 0 created", run.Output);
        Assert.Contains("templates  0 found, 1 created", run.Output);
        Assert.Contains("sales      0 found, 1 created", run.Output);

        var again = await RunAsync(later, "--email", email, "--apply");

        Assert.Contains("templates  1 found, 0 created", again.Output);
        Assert.Contains("days       0 created, 3 skipped (exist)", again.Output);
        Assert.Equal((1, 2, 2, 6), await CountAsync(id) is var counts ? (counts.Places, counts.Templates, counts.Sales, counts.Days) : default);
    }

    [Fact]
    public async Task A_shift_the_file_says_was_not_worked_stays_unworked_past_the_automatic_close()
    {
        var (signed, id, email) = await PersonAsync("restoreclose");
        var clock = api.Services.GetRequiredService<AppClock>();
        var yesterday = clock.Today.AddDays(-1);
        var before = yesterday.AddDays(-1);

        var recent = Sample
            .Replace("2025-08-01", yesterday.ToString("yyyy-MM-dd"))
            .Replace("\"worked\": true", "\"worked\": false")
            .Replace("2025-08-02", clock.Today.AddDays(30).ToString("yyyy-MM-dd"));

        Assert.Equal(RestoreRecordsCommand.Done, (await RunAsync(recent, "--email", email, "--apply")).Code);

        // Beside it, the same template planned the day before by the app's
        // own save: the close is due to pay that one, which is what shows it
        // ran over these days at all.
        var template = 0;

        await WithDbAsync(async db => template = await db.Shifts.Where(row => row.UserId == id).Select(row => row.Id).SingleAsync());

        await Read(await signed.Client.PutAsJsonAsync($"/shifter/v1/days/{before:yyyy-MM-dd}", new
        {
            shifts = new[] { new { shift_id = template, worked = false } },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        await WithDbAsync(async db => await new ShiftCloser(
                api.Services.GetRequiredService<IServiceScopeFactory>(),
                clock,
                api.Services.GetRequiredService<GoalCheckQueue>(),
                NullLogger<ShiftCloser>.Instance)
            .PassAsync(db, DateTime.UtcNow, TestContext.Current.CancellationToken));

        Assert.True(Assert.Single((await DayAsync(id, before)).Shifts!).Worked);

        var restored = Assert.Single((await DayAsync(id, yesterday)).Shifts!);

        Assert.False(restored.Worked);
        Assert.NotNull(restored.AutoClosedAtUtc);

        // A plan still ahead is left to the close, as any plan is.
        Assert.Null(Assert.Single((await DayAsync(id, clock.Today.AddDays(30))).Shifts!).AutoClosedAtUtc);
    }

    [Fact]
    public async Task The_address_is_matched_whatever_its_case()
    {
        var (_, id, email) = await PersonAsync("restorecase");

        var run = await RunAsync(Sample, "--email", "  " + email.ToUpperInvariant(), "--apply");

        Assert.Equal(RestoreRecordsCommand.Done, run.Code);
        Assert.Equal(3, (await CountAsync(id)).Days);
    }

    [Fact]
    public async Task An_address_nobody_has_exits_with_two_and_writes_nothing()
    {
        var before = 0;

        await WithDbAsync(async db => before = await db.Locations.CountAsync(row => row.Name == "Sample Place"));

        var run = await RunAsync(Sample, "--email", "nobody-here@example.test", "--apply");

        Assert.Equal(RestoreRecordsCommand.NoPerson, run.Code);
        Assert.Equal("", run.Output);
        Assert.Contains("No account", run.Error);

        await WithDbAsync(async db => Assert.Equal(before, await db.Locations.CountAsync(row => row.Name == "Sample Place")));
    }

    [Fact]
    public async Task A_broken_file_exits_with_sixty_four_and_writes_nothing()
    {
        var (_, id, email) = await PersonAsync("restorebroken");
        var before = await CountAsync(id);

        // Good but for one day: nothing of the rest is written either.
        var broken = Sample.Replace("\"2025-08-03\"", "\"03.08.2025\"");
        var run = await RunAsync(broken, "--email", email, "--apply");

        Assert.Equal(RestoreRecordsCommand.BadInput, run.Code);
        Assert.Contains("days[2].date", run.Error);
        Assert.Equal("", run.Output);
        Assert.Equal(before, await CountAsync(id));

        Assert.Equal(RestoreRecordsCommand.BadInput, (await RunAsync("{", "--email", email, "--apply")).Code);
        Assert.Equal(before, await CountAsync(id));
    }

    [Theory]
    [InlineData]
    [InlineData("--apply")]
    [InlineData("--email")]
    [InlineData("--email", "a@example.test", "--dry")]
    [InlineData("--email", "a@example.test", "--email", "b@example.test")]
    public async Task A_command_line_it_does_not_read_exits_with_sixty_four(params string[] args)
    {
        var run = await RunAsync(Sample, args);

        Assert.Equal(RestoreRecordsCommand.BadInput, run.Code);
        Assert.Contains("usage:", run.Error);
    }

    [Fact]
    public async Task A_day_written_while_the_restore_runs_undoes_the_whole_restore()
    {
        var (_, id, email) = await PersonAsync("restorerace");
        var before = await CountAsync(id);

        // The plan is made inside the transaction, so the race is staged at
        // the one point left: a row the plan could not see. A trigger stands
        // in for the person saving the last day of the file at that moment.
        var schema = Environment.GetEnvironmentVariable("SHIFTER_API_SCHEMA") ?? "e2e";

        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync($"""
            CREATE OR REPLACE FUNCTION {schema}.restore_race() RETURNS trigger AS $$
            BEGIN
              IF NEW."UserId" = {id} AND NEW."Date" = DATE '2025-08-02' THEN
                INSERT INTO {schema}."Days" ("UserId", "Date", "Version") VALUES ({id}, DATE '2025-08-03', 1);
              END IF;
              RETURN NEW;
            END $$ LANGUAGE plpgsql;
            CREATE TRIGGER restore_race BEFORE INSERT ON {schema}."Days"
              FOR EACH ROW EXECUTE FUNCTION {schema}.restore_race();
            """));

        try
        {
            var run = await RunAsync(Sample, "--email", email, "--apply");

            Assert.Equal(RestoreRecordsCommand.Failed, run.Code);
            Assert.Contains("nothing was written", run.Error);
            Assert.Equal(before, await CountAsync(id));
        }
        finally
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
                $"DROP TRIGGER IF EXISTS restore_race ON {schema}.\"Days\"; DROP FUNCTION IF EXISTS {schema}.restore_race();"));
        }
    }

    /// <summary>The command as the container runs it: <c>dotnet Shifter.dll restore-records</c>, the file on standard input.</summary>
    [Fact]
    public async Task The_built_application_runs_the_command_and_exits_with_its_code()
    {
        var (_, id, email) = await PersonAsync("restoreprocess");
        var ct = TestContext.Current.CancellationToken;

        async Task<Run> ProcessAsync(string input, params string[] args)
            => await CommandAsync(input, RestoreRecordsCommand.Name, args);

        async Task<Run> CommandAsync(string input, string command, params string[] args)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Shifter.dll"));
            start.ArgumentList.Add(command);

            foreach (var arg in args) start.ArgumentList.Add(arg);

            var schema = Environment.GetEnvironmentVariable("SHIFTER_API_SCHEMA") ?? "e2e";
            var baseline = Environment.GetEnvironmentVariable("ConnectionStrings__Shifter")
                ?? "Host=localhost;Port=5432;Database=shifter;Username=shifter_user;Password=shifter_pass";

            // The way the container hands it over: configuration in the
            // environment, and the production environment's name.
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            start.Environment["ConnectionStrings__Shifter"] =
                new NpgsqlConnectionStringBuilder(baseline) { SearchPath = schema }.ConnectionString;
            start.Environment["SHIFTER_JWT_KEY"] = "restore-process-test-key-thirty-two-chars";

            using var process = Process.Start(start)!;

            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();

            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);

            limit.CancelAfter(TimeSpan.FromMinutes(2));

            await process.WaitForExitAsync(limit.Token);

            return new Run(process.ExitCode, await output, await error);
        }

        var plan = await ProcessAsync(Sample, "--email", email);

        Assert.True(plan.Code == RestoreRecordsCommand.Done, plan.Error);
        // Standard output is the plan and nothing else: no log lines, no
        // «Now listening on», because nothing listens.
        Assert.StartsWith("Plan for account #", plan.Output);
        Assert.DoesNotContain("listening", plan.Output + plan.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, (await CountAsync(id)).Days);

        var applied = await ProcessAsync(Sample, "--email", email, "--apply");

        Assert.True(applied.Code == RestoreRecordsCommand.Done, applied.Error);
        Assert.Equal(3, (await CountAsync(id)).Days);

        Assert.Equal(RestoreRecordsCommand.NoPerson, (await ProcessAsync(Sample, "--email", "nobody-here@example.test")).Code);

        // A mistyped command is answered, not taken for a second server.
        var typo = await CommandAsync(Sample, "restore", "--email", email);

        Assert.Equal(RestoreRecordsCommand.BadInput, typo.Code);
        Assert.Contains("usage:", typo.Error);
        Assert.Equal("", typo.Output);
        Assert.Equal(RestoreRecordsCommand.BadInput, (await ProcessAsync("{\"version\": 1, \"extra\": 1}", "--email", email)).Code);
    }
}
