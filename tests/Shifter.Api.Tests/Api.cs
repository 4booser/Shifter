using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Npgsql;

using Shifter.Application.Features.business.Services;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The real application, over real HTTP, against a real Postgres.</summary>
public sealed class Api : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>A schema of its own inside the development database. Dropped on every start, so SHIFTER_API_SCHEMA names another for a run that has to leave this one be.</summary>
    private static readonly string Schema =
        Environment.GetEnvironmentVariable("SHIFTER_API_SCHEMA") ?? "e2e";

    private static readonly string Base =
        Environment.GetEnvironmentVariable("ConnectionStrings__Shifter")
        ?? "Host=localhost;Port=5432;Database=shifter;Username=shifter_user;Password=shifter_pass";

    private static string Connection(string schema) =>
        new NpgsqlConnectionStringBuilder(Base) { SearchPath = schema }.ConnectionString;

    /// <summary>The settings this host raises so that the suite can run at the speed of a machine.</summary>
    private const string SignInLimit = "RateLimits:AuthPerMinute";

    /// <summary>Counted per address for every account behind it, and every account here is behind the one address a test host has.</summary>
    private static readonly string[] PerAddress =
        ["RateLimits:ContactPerAddressPerHour", "RateLimits:JoinPerAddressPerHour", "RateLimits:JoinFailuresPerAddressPerHour", "RateLimits:EmailPerAddressPerHour"];

    private static readonly string[] Raised =
        ["RateLimits:ApiBurst", "RateLimits:ApiPerPeriod", SignInLimit, .. PerAddress];

    /// <summary>The same application with the limits a deployment has: nothing raised, so each is the number the code ships. Whoever tests a limit tests it here, and a host built this way is the proof that the limit in force is the shipped one rather than one a test wrote down.</summary>
    public WebApplicationFactory<Program> WithShippedLimits(Action<IWebHostBuilder>? also = null) =>
        WithWebHostBuilder(builder =>
        {
            // Blank, which the application reads as not set at all.
            foreach (string setting in Raised) builder.UseSetting(setting, string.Empty);

            also?.Invoke(builder);
        });

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);

        builder.UseSetting("ConnectionStrings:Shifter", Connection(Schema));
        builder.UseSetting("ConnectionStrings:Tokens", Connection(Schema));

        // A signing key, so the host does not refuse to start and so tokens
        // from one run cannot be used against another.
        builder.UseSetting("Jwt:Key", "integration-tests-key-thirty-two-chars!!");

        // The limiter is right for a person and wrong for a measurement that
        // writes three years of days as fast as it can. Raised here and
        // nowhere else — its own behaviour is tested separately.
        builder.UseSetting("RateLimits:ApiBurst", "100000");
        builder.UseSetting("RateLimits:ApiPerPeriod", "100000");

        // The same for signing in: every test here registers and signs in an
        // account of its own, all from the one address a test host has, which
        // is some hundreds of them a minute against the ten a person gets.
        // The limits that are counted per account stay as shipped, since an
        // account here lives for one test.
        builder.UseSetting(SignInLimit, "100000");

        // And for the counts kept per address beside those per account: the
        // whole suite joins teams and answers adverts from that one address.
        foreach (string setting in PerAddress) builder.UseSetting(setting, "100000");

        // A phone client id, so the config endpoint has one to hand back.
        // Android stays unset on purpose: the same test reads its null.
        builder.UseSetting("Google:IosClientId", "ios-tests.apps.googleusercontent.com");

        // The close job only runs here when a test calls it, at a moment the
        // test chose. Left ticking on the real clock it would turn the planned
        // shifts other tests rely on into worked ones, once a minute. Single,
        // so a change to how it is registered fails here instead of quietly
        // putting the ticking back.
        builder.ConfigureTestServices(services => services.Remove(services.Single(
            entry => !entry.IsKeyedService && entry.ImplementationType == typeof(ShiftCloser))));

        // The same for the sweep that fills in payment rates: left running it
        // would ask the real bank about whatever payments other tests wrote,
        // at moments nobody chose. Tests that need it run one sweep by hand.
        builder.ConfigureTestServices(services => services.Remove(services.Single(
            entry => !entry.IsKeyedService
                && entry.ImplementationType == typeof(Shifter.Application.Features.Money.PayoutRateWorker))));

        // And the hourly sweep of expired demonstrations: on the real clock it
        // would take a demonstration a test is in the middle of looking at.
        // The test of the sweep runs one pass by hand.
        builder.ConfigureTestServices(services => services.Remove(services.Single(
            entry => !entry.IsKeyedService
                && entry.ImplementationType == typeof(Shifter.Application.Features.Demo.DemoSweeper))));

        // And the carrying over of old photos two minutes after the start: in
        // a run longer than that it would land between a test writing photos
        // in the old way and carrying them over itself, and carry them twice.
        // The tests of it run it by hand.
        builder.ConfigureTestServices(services => services.Remove(services.Single(
            entry => !entry.IsKeyedService
                && entry.ImplementationType == typeof(Shifter.Application.Features.Gigs.LegacyGigPhotoCatchUp))));
    }

    public async ValueTask InitializeAsync()
    {
        await using (var admin = new NpgsqlConnection(Base))
        {
            await admin.OpenAsync();

            // Dropped and remade rather than migrated forward: the point is to
            // watch the whole history apply to an empty schema, which is what
            // a deployment does and what nothing else here checks.
            await using var reset = new NpgsqlCommand(
                $"DROP SCHEMA IF EXISTS {Schema} CASCADE; CREATE SCHEMA {Schema};", admin);

            await reset.ExecuteNonQueryAsync();
        }

        using var scope = Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<TokensDbContext>().Database.MigrateAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
    }

    /// <summary>A signed-in client with an account of its own, on this host or one a test built from it. On a host with the shipped limits each needs an address of its own to arrive from: registering and signing in are two of the ten attempts a minute one address gets.</summary>
    public async Task<Signed> SignInAsync(
        string who, WebApplicationFactory<Program>? host = null, string? from = null)
    {
        var client = (host ?? this).CreateClient();
        var login = $"{who}{Random.Shared.Next(100_000, 999_999)}";

        if (from is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", from);

        var registered = await client.PostAsJsonAsync(
            "/shifter/v1/auth/user/register",
            new { login, password = "Integration1@x", first_name = "Тест", last_name = "Тестов" });

        if (!registered.IsSuccessStatusCode)
            throw new Exception($"register: {await registered.Content.ReadAsStringAsync()}");

        var response = await client.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login, password = "Integration1@x" });

        if (!response.IsSuccessStatusCode)
            throw new Exception($"login: {await response.Content.ReadAsStringAsync()}");

        var token = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("access_token").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Signed(client, login);
    }

    /// <summary>Waits out the goal checks already asked for: they run beside the request now, so a test reading what they did has to let them finish.</summary>
    public async Task GoalChecksAsync(IServiceProvider? services = null)
    {
        var queue = (services ?? Services).GetRequiredService<GoalCheckQueue>();
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (queue.Unfinished > 0)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"{queue.Unfinished} goal checks never finished.");

            await Task.Delay(10);
        }
    }

    /// <summary>Waits out the briefs the model was asked to word: it words them behind the answer now, so a test reading its words has to let it finish.</summary>
    public async Task BriefWordingsAsync(IServiceProvider? services = null)
    {
        var queue = (services ?? Services).GetRequiredService<Shifter.Application.Features.Brief.BriefWordingQueue>();
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (queue.Unfinished > 0)
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"{queue.Unfinished} brief wordings never finished.");

            await Task.Delay(10);
        }
    }

    /// <summary>Moves an account's start back by this many days, for what the board only gives an account that has been around: a public page for its listings.</summary>
    public async Task AgeAsync(string login, int days)
    {
        using var scope = Services.CreateScope();
        var then = DateTime.UtcNow.AddDays(-days);

        await scope.ServiceProvider.GetRequiredService<ShifterDbContext>()
            .Users.Where(user => user.Login == login)
            .ExecuteUpdateAsync(row => row.SetProperty(user => user.CreatedAt, then));
    }

    public sealed record Signed(HttpClient Client, string Login);

    private static int _address;

    /// <summary>An address nobody else in this run has used, for a caller that has to be counted on its own.</summary>
    public static string SomeAddress()
    {
        int n = Interlocked.Increment(ref _address);

        return $"10.77.{n / 250 % 250}.{n % 250 + 1}";
    }
}

/// <summary>One host for the whole run: booting it per test costs seconds each.</summary>
[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<Api>;