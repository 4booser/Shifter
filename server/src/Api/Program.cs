using Microsoft.OpenApi;
using Serilog;
using Shifter.Api.Extensions;
using Shifter.Api.Middlewares;
using Shifter.Application.Features;
using Shifter.Infrastructure;

// Running the built binary directly skips launchSettings.json, so the
// environment is whatever the shell happens to say — usually Production. A
// Debug build is a developer machine no matter what the variable claims, and
// that is the signal the local fallbacks key off. A Release build never gets
// them, so a real deployment still refuses to start half-configured.
#if DEBUG
const bool local = true;
#else
const bool local = false;
#endif

// Bootstrap logger: captures failures that happen before the host is built.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

// `dotnet Shifter.dll restore-records …` is the same application, configured
// and wired the same way, that runs one command and exits instead of serving:
// nothing listens and nothing in the background starts, because the host is
// built and never run. Its words are not configuration, so the host is not
// handed them.
bool restoring = Shifter.Application.Features.Records.RestoreRecordsCommand.Named(args);

if (Shifter.Application.Features.Records.RestoreRecordsCommand.Unknown(args))
{
    Console.Error.WriteLine($"Unknown command «{args[0]}».");
    Console.Error.WriteLine(Shifter.Application.Features.Records.RestoreRecordsCommand.Usage);

    return Shifter.Application.Features.Records.RestoreRecordsCommand.BadInput;
}

try
{
    var builder = WebApplication.CreateBuilder(restoring ? [] : args);

    builder.Services.AddSerilog((services, loggerConfiguration) =>
    {
        // The command's report is its standard output, so the log keeps to
        // standard error and to what is worth an administrator's attention.
        if (restoring)
        {
            Shifter.Application.Features.Records.RestoreRecordsCommand.Quiet(loggerConfiguration);

            return;
        }

        loggerConfiguration
            .ReadFrom.Configuration(builder.Configuration)
            .ReadFrom.Services(services)
            // Two writes meeting on a key is an ordinary event with an ordinary
            // answer, and EF reporting each one as an error buried the real ones.
            .Filter.ByExcluding(Shifter.Api.Middlewares.GlobalExceptionMiddleware.IsEfReportingAnotherWrite);
    });

    // No [ApiController] on the controllers, so a body that is not JSON of the
    // right shape reached the action as null; this answers it instead.
    builder.Services.AddControllers(options => options.Filters.Add<Shifter.Api.Middlewares.MalformedBodyFilter>());

    // First of the hosted services, so it is made as the host starts rather
    // than when somebody first asks for the status page.
    builder.Services.AddSingleton<ProcessStart>();
    builder.Services.AddHostedService(provider => provider.GetRequiredService<ProcessStart>());
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        // The document is what the clients' types are generated from
        // (shared/api/schema.ts), so a string the server always writes must
        // not come out as one that may be null.
        options.SupportNonNullableReferenceTypes();

        // And a nested record that may be null must say so: a bare $ref
        // cannot carry «nullable» in OpenAPI 3.0, so such a property is
        // written as allOf of the one reference, which can.
        options.UseAllOfToExtendReferenceSchemas();

        // An action that answers in more than one shape says so: sign-in
        // gives tokens, or a ticket for the second factor.
        options.OperationFilter<AlsoAnswersFilter>();

        // Lets Swagger UI send the bearer token via its "Authorize" button.
        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Paste the access_token returned by the auth endpoints."
        });

        options.AddSecurityRequirement(_ => new OpenApiSecurityRequirement
        {
            { new OpenApiSecuritySchemeReference("Bearer"), new List<string>() }
        });
    });
    builder.Services.AddApplication(builder.Configuration, local);
    builder.Services.AddHardening(builder.Configuration);
    builder.Services.AddJwtAuthentication();
    builder.Services.AddInfrastructure(
        builder.Configuration,
        local || builder.Environment.IsDevelopment());

    var app = builder.Build();

    if (restoring)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);

        return await Shifter.Application.Features.Records.RestoreRecordsCommand.RunAsync(
            app.Services, args[1..], input, Console.Out, Console.Error, CancellationToken.None);
    }

    // First in the pipeline: everything after it — the request log, the rate
    // limiter's per-address partition — reads the caller's address, and behind
    // the proxy that address is the proxy itself unless this runs first.
    app.UseForwardedHeaders();

    // The path is redacted on the routes where the path *is* the credential.
    // A calendar feed token and a webhook token are the only key to somebody's
    // whole shift history, and they were written to the log of every request —
    // permanently, in cleartext, to anybody who can read `docker logs` or
    // whatever ships them onward. A roster's slug is the same kind of key, to
    // the names and hours of people who never signed up for anything.
    //
    // Each line also says which build of the app asked, from the header the
    // phone sends, or «none»: whether a build an old branch is kept for is
    // still out there is read from here, not guessed from the shape of a body.
    app.UseSerilogRequestLogging(options =>
    {
        // This host's own logger rather than the static one the middleware
        // falls back to: the static is shared by every host in a process and
        // emptied by the CloseAndFlush below, which a test host's entry point
        // reaches on its own thread while the host it built is still serving.
        options.Logger = app.Services.GetService<Serilog.ILogger>();
        options.MessageTemplate =
            "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms from {Client}";
        options.GetMessageTemplateProperties = (context, path, elapsed, status) =>
        [
            new Serilog.Events.LogEventProperty("RequestMethod",
                new Serilog.Events.ScalarValue(context.Request.Method)),
            new Serilog.Events.LogEventProperty("RequestPath",
                new Serilog.Events.ScalarValue(Redact(path))),
            new Serilog.Events.LogEventProperty("StatusCode",
                new Serilog.Events.ScalarValue(status)),
            new Serilog.Events.LogEventProperty("Elapsed",
                new Serilog.Events.ScalarValue(elapsed)),
            new Serilog.Events.LogEventProperty("Client",
                new Serilog.Events.ScalarValue(Shifter.Application.Features.Clients.ClientVersion.Tag(
                    context.Request.Headers[Shifter.Application.Features.Clients.ClientVersion.Header]))),
        ];
    });

    app.UseMiddleware<GlobalExceptionMiddleware>();

    // A refusal that left the response empty — no route under /shifter/, a
    // method a route does not take, a bare NotFound() — gets the same body as
    // every other.
    app.UseErrorEnvelopeForEmptyRefusals();
    app.UseMiddleware<Shifter.Api.Middlewares.QueryCountMiddleware>();

    // Configure the HTTP request pipeline.
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    // No HTTPS redirection here, deliberately. In production the app never
    // speaks TLS: Caddy terminates it and forwards plain HTTP over a private
    // network, so a redirect from here either points at a port nothing listens
    // on (bare IP) or bounces the browser between the two forever (domain).
    // The edge already sends http to https on its own, which is where that
    // decision belongs.

    // Serves the exported Next.js bundle that `dotnet publish` builds into
    // wwwroot. In development the SPA is normally served by `next dev` instead.
    //
    // The export writes one file per route — dashboard.html, stats.html — and
    // browsers ask for /dashboard. Rewriting here, before the static files
    // middleware, is one rule instead of a directory convention per route.
    app.Use(async (context, next) =>
    {
        var path = context.Request.Path.Value ?? string.Empty;

        if (path.Length > 1
            && !path.StartsWith("/shifter/", StringComparison.Ordinal)
            && !Path.HasExtension(path))
        {
            // /dashboard/ is /dashboard: a trailing slash names the same page,
            // not an address the app has none for.
            var page = path.TrimEnd('/');
            var candidate = Path.Combine(
                app.Environment.WebRootPath ?? string.Empty,
                page.TrimStart('/') + ".html");

            if (page.Length > 0 && File.Exists(candidate))
            {
                context.Request.Path = page + ".html";

                // WebApplication slips UseRouting in ahead of user middleware,
                // so by the time this runs the SPA fallback has already been
                // matched for the extensionless path — and the static files
                // middleware steps aside whenever an endpoint is set. Clearing
                // it hands the rewritten path back to static files.
                context.SetEndpoint(null);
            }
        }

        await next();
    });

    app.UseDefaultFiles();
    app.UseStaticFiles();

    app.UseCors(HardeningExtensions.CorsPolicy);

    // Must sit between routing and the endpoints: authentication reads the
    // bearer token, authorization enforces [Authorize] on the matched endpoint.
    app.UseAuthentication();

    // After authentication, not before: the limiter partitions signed-in
    // callers by account, and the claims it reads only exist once the bearer
    // token has been validated. Validating a token is cheap next to the
    // handlers this protects.
    app.UseRateLimiter();

    app.UseAuthorization();

    // After authorization: only a request somebody is going to read the body
    // of sets its bytes aside.
    app.UseBodyBudget();

    // Beside the limits above, which count every attempt: the invite codes
    // that let nobody in are counted on their own.
    app.UseJoinFailures();

    // No limit is named here. The general one covers every controller from
    // inside the limiter itself, which leaves the name on a route free to mean
    // the stricter limit that route asked for.
    app.MapControllers();

    // Unauthenticated on purpose: a load balancer has no token to present.
    // It reports only whether each database answers, never why.
    app.MapHealthChecks("/health").AllowAnonymous();

    // An address the app has no page for is answered with its «no such page»,
    // under a 404 (see ContentPolicy.NotFoundPage). Every page the app has is
    // a file of the export, found by the rewrite above, so nothing here needs
    // a shell to boot into. It used to be index.html: the landing, built for
    // «/» alone, then drawn at an address it was not built for. Paths under
    // shifter/ are excluded so that unknown API routes still return 404
    // rather than a page of HTML. The public pages under g/ and r/ are
    // controller routes, which outrank this anyway; they are excluded so a
    // request those routes refuse is not answered with the app's page either.
    app.MapFallbackToFile("{*path:nonfile:regex(^(?!shifter/|g/|r/).*$)}", ContentPolicy.NotFoundPage);

    app.Run();

    return 0;
}
catch (Exception exception) when (exception is not HostAbortedException)
{
    Log.Fatal(exception, "Shifter API terminated unexpectedly.");

    return 1;
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>Hides a secret that travels in a path.</summary>
static string Redact(string path)
{
    foreach (string prefix in new[] { "/feed/", "/shifter/v1/hooks/", "/r/" })
    {
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

        return $"{prefix}[token]";
    }

    return path;
}

/// <summary>Named so a test host can boot the real application.</summary>
public partial class Program;
