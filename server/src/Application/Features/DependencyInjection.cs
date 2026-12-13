using System.Text;
using Shifter.Application.Common.Options;
using Shifter.Application.Features.Auth.Services;
using Shifter.Application.Features.Auth.Services.Interfaces;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Application.Features.Push;
using Shifter.Application.Features.Webhooks.Services;
using Shifter.Application.Features.Webhooks.Services.Interfaces;

// System.EventHandler is a delegate that every file gets through the implicit
// usings, and an unqualified EventHandler here means neither of them.
using EventHandler = Shifter.Application.Features.Business.Services.EventHandler;

namespace Shifter.Application.Features;

public static class DependencyInjection
{
    /// <summary>Only ever used by a Debug build with nothing configured.</summary>
    private const string LocalKey = "shifter-local-development-key-not-for-any-real-use";

    public static IServiceCollection AddApplication(
        this IServiceCollection services,
        IConfiguration configuration,
        bool allowLocalKey = false)
    {
        // The signing key is never committed. SHIFTER_JWT_KEY wins where it is
        // set; otherwise the value comes from configuration, which in practice
        // means appsettings.Development.json for a local run and user-secrets
        // or the environment everywhere else. ValidateOnStart turns a missing
        // key into a startup failure rather than tokens that quietly fail to
        // validate at runtime.
        string? fromEnvironment = configuration["SHIFTER_JWT_KEY"];

        services.AddOptions<TokenOptions>()
            .Bind(configuration.GetSection(TokenOptions.SectionName))
            .PostConfigure(options =>
            {
                if (!string.IsNullOrWhiteSpace(fromEnvironment))
                {
                    options.Key = fromEnvironment;

                    return;
                }

                if (!string.IsNullOrWhiteSpace(options.Key) || !allowLocalKey) return;

                Serilog.Log.Warning(
                    "No signing key configured; using the built-in development key. "
                    + "Set SHIFTER_JWT_KEY before this runs anywhere but your own machine.");

                options.Key = LocalKey;
            })
            .Validate(
                options => Encoding.UTF8.GetByteCount(options.Key) >= 32,
                "No signing key. Set the SHIFTER_JWT_KEY environment variable to at "
                + "least 32 bytes of random data (openssl rand -base64 48).")
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.Issuer),
                "TokenOptions:Issuer is missing.")
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.Audience),
                "TokenOptions:Audience is missing.")
            .Validate(
                options => options.AccessTokenLifetimeMinutes > 0,
                "TokenOptions:AccessTokenLifetimeMinutes must be positive.")
            .Validate(
                options => options.RefreshTokenLifetimeDays > 0,
                "TokenOptions:RefreshTokenLifetimeDays must be positive.")
            .ValidateOnStart();

        services.AddScoped<IJwtService, JwtService>();
        services.AddScoped<SignInService>();
        services.AddScoped<SessionService>();
        services.AddScoped<Shifter.Application.Features.Account.Services.AccountService>();
        services.AddScoped<Shifter.Application.Features.Account.Services.AccountSessions>();
        services.AddScoped<Shifter.Application.Features.Account.Services.AccountProfile>();
        services.AddScoped<Shifter.Application.Features.Account.Services.ConsentsService>();
        services.AddScoped<Shifter.Application.Features.Demo.DemoService>();
        services.AddScoped<Shifter.Application.Features.Feed.FeedService>();
        services.AddScoped<Shifter.Application.Features.Diagnostics.StatusService>();
        services.AddScoped<Shifter.Application.Features.Share.SharedPages>();

        // Web push: options may be empty, in which case the sender reports
        // itself disabled and the scheduler exits without a single pass.
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.Section));

        // Photo import: same contract — no key, no feature, no crash.
        services.Configure<Shifter.Application.Features.Import.ImportOptions>(
            configuration.GetSection(Shifter.Application.Features.Import.ImportOptions.Section));
        services.AddHttpClient();
        services.AddHttpContextAccessor();
        services.AddScoped<Shifter.Application.Features.Import.PhotoImportService>();

        // Built by hand, so the sender always connects over its own transport
        // whatever message handlers the container comes to hold.
        services.AddSingleton(provider => new PushSender(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PushOptions>>(),
            provider.GetRequiredService<ILogger<PushSender>>()));
        services.AddScoped<ExpoPushSender>();
        services.AddScoped<IPushNotifier, PushNotifier>();
        services.AddScoped<PushDevices>();
        services.AddScoped<BrowserSubscriptions>();
        services.AddScoped<Shifter.Application.Features.Auth.Services.TwoFactorService>();

        services.Configure<Shifter.Application.Features.Telegram.TelegramOptions>(
            configuration.GetSection(Shifter.Application.Features.Telegram.TelegramOptions.Section));
        services.AddScoped<Shifter.Application.Features.Telegram.TelegramLinkCodes>();
        services.AddSingleton<Shifter.Application.Features.Telegram.ITelegramLease, Shifter.Application.Features.Telegram.TelegramLease>();
        services.AddSingleton<Shifter.Application.Features.Telegram.ITelegramPosition, Shifter.Application.Features.Telegram.TelegramPositions>();
        services.AddScoped<Shifter.Application.Features.Telegram.TelegramAccess>();
        services.AddSingleton<Shifter.Application.Features.Telegram.TelegramBotService>();
        services.AddHostedService(provider =>
            provider.GetRequiredService<Shifter.Application.Features.Telegram.TelegramBotService>());
        services.AddScoped<Shifter.Application.Features.Teams.Services.TeamService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.TeamAdminService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.JoinRequestService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.RotaService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.GigOutings>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.CoverService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.PlannerService>();
        services.AddScoped<Shifter.Application.Features.Teams.Services.SwapService>();
        services.AddScoped<Shifter.Application.Features.Rosters.RosterService>();
        services.Configure<Shifter.Application.Features.Brief.BriefOptions>(
            configuration.GetSection(Shifter.Application.Features.Brief.BriefOptions.Section));
        // One for the whole application: it is the count of calls made, and a
        // count kept per request would start from nothing every time.
        services.AddSingleton<Shifter.Application.Features.Brief.ModelBudget>();
        services.AddScoped<Shifter.Application.Features.Brief.GeminiClient>();
        services.AddScoped<Shifter.Application.Features.Brief.GeminiBriefClient>();
        services.AddScoped<Shifter.Application.Features.Brief.BriefService>();
        // The model words a brief behind the answer that already holds ours.
        services.AddSingleton<Shifter.Application.Features.Brief.BriefWordingQueue>();
        services.AddHostedService<Shifter.Application.Features.Brief.BriefWordingWorker>();
        services.AddHostedService<Shifter.Application.Features.Brief.BriefSweeper>();
        services.AddScoped<Shifter.Application.Features.Assistant.GeminiAssistantClient>();
        services.AddScoped<Shifter.Application.Features.Assistant.AssistantService>();
        services.AddScoped<Shifter.Application.Features.Assistant.RaiseCaseService>();
        // One for the whole application: it remembers that the bank is not
        // answering, and a memory kept per request would wait on a hung bank
        // every time.
        services.AddSingleton<Shifter.Application.Features.Money.NbuRateClient>();
        // A singleton because the bank allows one call every five minutes and
        // the answer is the same for everybody: a scoped client would ask once
        // per request and be refused for its trouble.
        services.AddSingleton<Shifter.Application.Features.Money.MonoRateClient>();
        services.AddScoped<Shifter.Application.Features.Gigs.MarketService>();
        services.AddScoped<Shifter.Application.Features.Import.CsvImportService>();
        services.AddScoped<Shifter.Application.Features.Tax.TaxService>();
        services.AddScoped<Shifter.Application.Features.Tax.TaxProfiles>();
        services.AddScoped<Shifter.Application.Features.Business.Services.DraftPricer>();
        services.AddScoped<Shifter.Application.Features.Papers.PapersService>();
        services.AddScoped<Shifter.Application.Features.Papers.TakeoutService>();
        services.AddScoped<Shifter.Application.Features.Papers.ChronicleService>();
        services.AddScoped<Shifter.Application.Features.Rhythm.RhythmService>();
        services.AddScoped<Shifter.Application.Features.Gigs.CityCompareService>();
        services.AddScoped<Shifter.Application.Features.Health.RecordsHealthService>();
        services.AddScoped<Shifter.Application.Features.Weather.OpenMeteoClient>();
        services.AddScoped<Shifter.Application.Features.Weather.WeatherService>();
        services.AddScoped<Shifter.Application.Features.Money.RateService>();
        // Payments are written down without waiting on the bank; their rate is
        // filled in afterwards, nudged by the save and swept for regardless.
        services.AddSingleton<Shifter.Application.Features.Money.PayoutRateQueue>();
        services.AddScoped<Shifter.Application.Features.Money.PayoutRateFiller>();
        services.AddHostedService<Shifter.Application.Features.Money.PayoutRateWorker>();
        services.AddScoped<Shifter.Application.Features.Business.Services.DayAuditWriter>();
        services.AddScoped<Shifter.Application.Features.Business.Services.ShiftPlacer>();
        services.AddScoped<Shifter.Application.Features.Business.Services.GoalCelebrator>();
        services.AddSingleton<Shifter.Application.Features.Business.Services.GoalCheckQueue>();
        services.AddHostedService<Shifter.Application.Features.Business.Services.GoalCheckWorker>();
        services.AddScoped<Shifter.Application.Features.Gigs.GigService>();
        services.AddHostedService<Shifter.Application.Features.Gigs.LegacyGigPhotoCatchUp>();
        // The board's moderation: who looks after it, from configuration, and
        // how much history an account needs. Nothing set means nobody is an
        // admin, a week for an account to be established, and three
        // established complaints to take a thing down until somebody looks.
        services.Configure<Shifter.Application.Features.Gigs.ModerationOptions>(
            configuration.GetSection(Shifter.Application.Features.Gigs.ModerationOptions.Section));
        services.AddScoped<Shifter.Application.Features.Gigs.GigModeration>();
        services.Configure<Shifter.Application.Features.Mail.MailOptions>(
            configuration.GetSection(Shifter.Application.Features.Mail.MailOptions.Section));
        services.AddScoped<Shifter.Application.Features.Mail.MailSender>();
        services.AddSingleton<Shifter.Application.Features.Mail.MailQueue>();
        services.AddHostedService(provider =>
            provider.GetRequiredService<Shifter.Application.Features.Mail.MailQueue>());
        services.AddScoped<Shifter.Application.Features.Auth.Services.PasswordResetService>();
        services.AddHostedService<PushScheduler>();
        services.AddHostedService<ShiftCloser>();
        services.AddHostedService<Shifter.Application.Features.Mail.MonthlyLetterService>();
        services.AddHostedService<Shifter.Application.Features.Auth.Services.SignInSweeper>();
        services.AddHostedService<Shifter.Application.Features.Demo.DemoSweeper>();
        services.AddSingleton<IHasher, Hasher>();
        services.AddScoped<IAuthTokenIssuer, AuthTokenIssuer>();
        services.AddSingleton<Shifter.Application.Features.Auth.Services.LoginThrottle>();
        services.AddSingleton<Shifter.Application.Features.Auth.Services.RenewalAttempts>();
        services.AddSingleton<Shifter.Application.Features.Auth.Services.IGoogleCredentials, Shifter.Application.Features.Auth.Services.GoogleCredentials>();
        services.AddSingleton<Shifter.Application.Features.Auth.Services.IPasswordCheck, Shifter.Application.Features.Auth.Services.PasswordCheck>();
        services.AddSingleton(provider => new Shifter.Application.Features.Auth.Services.TrustedDevice(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Shifter.Application.Common.Options.TokenOptions>>()));

        // One clock for the whole app, so "today" means the same thing in the
        // reconciliation, the rate history and a place's current pay period.
        services.AddSingleton(new Shifter.Application.Common.Time.AppClock(
            configuration["App:TimeZone"]));

        // And one answer to what date it is for the person asking, read once
        // a request, for every window that ends on their today.
        services.AddScoped<Shifter.Application.Common.Time.UserToday>();

        services.AddScoped<IShiftHandler, ShiftHandler>();
        services.AddScoped<ISalesHandler, SalesHandler>();
        services.AddScoped<IDayHandler, DayHandler>();
        services.AddScoped<IPayoutHandler, PayoutHandler>();
        services.AddScoped<IExpenseHandler, ExpenseHandler>();
        services.AddScoped<DocumentHandler>();
        services.AddScoped<GoalCheerHistory>();
        services.AddScoped<DayHistory>();
        services.AddScoped<Shifter.Application.Features.Mail.LetterSubscriptions>();
        services.AddScoped<Shifter.Application.Features.Gigs.UrgentAlerts>();
        services.AddScoped<IGoalHandler, GoalHandler>();
        services.AddScoped<ILocationHandler, LocationHandler>();
        services.AddScoped<IReconciliationHandler, ReconciliationHandler>();
        services.AddScoped<IEventHandler, EventHandler>();
        services.AddScoped<IEventTemplateHandler, EventTemplateHandler>();

        services.AddScoped<IWebhookHandler, WebhookHandler>();
        services.AddScoped<IWebhookIngestHandler, WebhookIngestHandler>();

        return services;
    }
}
