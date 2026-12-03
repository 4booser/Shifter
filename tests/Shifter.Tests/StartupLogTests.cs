using Microsoft.Extensions.Configuration;

using Serilog;
using Serilog.Core;
using Serilog.Events;

using Xunit;

namespace Shifter.Tests;

/// <summary>What the shipped log settings let through, read the way the host reads them.</summary>
public class StartupLogTests
{
    private static Logger Shipped()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(directory!.FullName, "server/appsettings.json"))
            .Build();

        return new LoggerConfiguration().ReadFrom.Configuration(configuration).CreateLogger();
    }

    private static bool Writes(Logger logger, string source, LogEventLevel level)
        => logger.ForContext(Constants.SourceContextPropertyName, source).IsEnabled(level);

    [Fact]
    public void A_start_leaves_a_line_in_the_log()
    {
        using Logger logger = Shipped();

        // "Now listening on", "Application started": the host writes them at
        // Information, and they are what tells a container that came back
        // from one that never went away.
        Assert.True(Writes(logger, "Microsoft.Hosting.Lifetime", LogEventLevel.Information));
    }

    [Fact]
    public void The_rest_of_the_framework_still_speaks_only_to_warn()
    {
        using Logger logger = Shipped();

        Assert.False(Writes(logger, "Microsoft.AspNetCore.Routing.EndpointMiddleware", LogEventLevel.Information));
        Assert.False(Writes(logger, "Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Information));
        Assert.False(Writes(logger, "Microsoft.Extensions.Hosting.Internal.Host", LogEventLevel.Information));
        Assert.True(Writes(logger, "Microsoft.AspNetCore.Server.Kestrel", LogEventLevel.Warning));
    }
}
