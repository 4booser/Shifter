using Microsoft.EntityFrameworkCore;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Commands;
using Shifter.Application.Common.Repositories;
using Shifter.Infrastructure.Repositories.Queries;

namespace Shifter.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Where a local database lives when nobody has said otherwise.</summary>
    private const string LocalTemplate =
        "Host=localhost;Port=5432;Database={0};Username=shifter_user;Password=0000";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        // Credentials are not committed: outside development this arrives as
        // ConnectionStrings__Shifter.
        //
        // In development a missing value falls back to localhost instead of
        // refusing to start. Running the built binary directly skips
        // launchSettings.json, so the environment is whatever the shell says —
        // and failing to boot over a database that was always going to be on
        // localhost helps nobody. In production it still throws: a server
        // quietly talking to its own loopback is a far worse outcome.
        var shifterDb = configuration.GetConnectionString("Shifter")
                        ?? Fallback("shifter", isDevelopment, "Shifter");

        // Bounded in the connection string, and told to ride out a blip rather
        // than surface it as a 500. There used to be a second context for the
        // refresh tokens, in a database of its own; two pools at Npgsql's
        // default of a hundred each against a Postgres that allows a hundred
        // in total once answered a burst with "sorry, too many clients
        // already", which also failed the health probes.
        // The counter rides inside the options: there is no registration
        // order to get wrong, which is how the last one reported zero.
        services.AddDbContext<ShifterDbContext>(options =>
            options.UseNpgsql(shifterDb, Tuning).AddInterceptors(new QueryCounter()));

        services.AddScoped<IUserCommand, UserCommand>();
        services.AddScoped<IUserQuery, UserQuery>();

        // One for the process: it is the memory of which sign-ins were seen
        // live a moment ago, and everything that ends one tells it so.
        services.AddSingleton<SessionGate>();
        services.AddScoped<ITokenCommand, TokenCommand>();
        services.AddScoped<IPhotoReadingCount, PhotoReadingCount>();
        services.AddScoped<ITokenQuery, TokenQuery>();
        
        services.AddScoped<IShifterCommand, ShifterCommand>();
        services.AddScoped<IShifterQuery, ShifterQuery>();
        services.AddScoped<ITeamRepository, TeamRepository>();
        services.AddScoped<IWebhookRepository, WebhookRepository>();
        
        return services;
    }

    private static string Fallback(string database, bool isDevelopment, string name)
    {
        if (!isDevelopment)
        {
            throw new InvalidOperationException(
                $"No '{name}' connection string. Set ConnectionStrings__{name}.");
        }

        Serilog.Log.Warning(
            "No '{Name}' connection string configured; falling back to localhost/{Database}. "
            + "Set ConnectionStrings__{Name} to point somewhere else.",
            name,
            database);

        return string.Format(LocalTemplate, database);
    }

    /// <summary>What the context is allowed to take from the database, and how it behaves when the connection wobbles.</summary>
    private static void Tuning(Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.NpgsqlDbContextOptionsBuilder options)
    {
        options.MaxBatchSize(100);
        options.CommandTimeout(30);
        options.EnableRetryOnFailure(3, TimeSpan.FromSeconds(2), null);
    }
}
