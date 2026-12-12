using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Shifter.Application.Common.Exceptions;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Extensions;

/// <summary>The things that keep the API standing up in public: a limit on how fast credentials can be guessed, a health…</summary>
public static class HardeningExtensions
{
    /// <summary>Applied to the endpoints where a password or a code is tried, set or sent for.</summary>
    public const string AuthPolicy = "auth";

    /// <summary>Actions that hand somebody's phone number to a stranger, or take one.</summary>
    public const string ContactPolicy = "contact";

    /// <summary>The questions and photographs a model somebody pays for is asked to answer.</summary>
    public const string AssistantPolicy = "assistant";

    /// <summary>Crash reports from the browser.</summary>
    public const string ClientErrorPolicy = "client-error";

    /// <summary>What the app's content policy refused in somebody's browser.</summary>
    public const string ContentPolicyPolicy = "csp";

    /// <summary>The count of screens opened.</summary>
    public const string SeenPolicy = "seen";

    /// <summary>The calendar feed, read by link.</summary>
    public const string FeedPolicy = "feed";

    /// <summary>Joining a team by its invite code.</summary>
    public const string JoinPolicy = "team-join";

    /// <summary>Attaching an address to the account, which says whether another account already has it.</summary>
    public const string EmailPolicy = "email";

    /// <summary>Bot link codes for an account.</summary>
    public const string TelegramPolicy = "telegram";

    /// <summary>Complaints about the gig board, and blocks.</summary>
    public const string ReportPolicy = "gig-report";

    /// <summary>The photos of the gig board, counted in a bucket of their own rather than the API's.</summary>
    public const string PhotoPolicy = "gig-photo";

    public const string CorsPolicy = "spa";

    /// <summary>The most a request may carry where its route does not name a size of its own. Everything the clients send as JSON is a small fraction of this; the routes that take a file or photographs say how much they take.</summary>
    public const long BodyBytes = 1_000_000;

    public static IServiceCollection AddHardening(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Every page of the exported app is sent with its own content policy.
        // Configured here rather than passed to UseStaticFiles so the SPA
        // fallback, which builds its own static-files step from these options,
        // sends it with index.html too. Only a plain «true» enforces it: a
        // typo in a setting must leave the site reporting, not refuse to start
        // and not lock it down by accident.
        bool enforce = bool.TryParse(configuration[ContentPolicy.EnforceSetting], out bool asked) && asked;

        services.Configure<StaticFileOptions>(options =>
            options.OnPrepareResponse = ContentPolicy.ForAppPages(enforce));

        // A body is read whole before a handler sees any of it, so a size a
        // handler checks is checked after the memory is already spent. Here
        // it is settled from the length the request declares, before the
        // reading starts.
        services.Configure<KestrelServerOptions>(options =>
            options.Limits.MaxRequestBodySize = BodyBytes);

        // And how much of that may be arriving at once. Twenty megabytes for
        // everybody is two of the largest photographs a route takes with room
        // beside them; ten for one caller is one of them and a listing.
        services.AddSingleton(_ => new BodyBudget(
            Setting(configuration, "BodyBytesAtOnce", 20_000_000),
            Setting(configuration, "BodyBytesPerClient", 10_000_000),
            Setting(configuration, "BodyBytesPerSecond", 4_096)));

        // In production Caddy is the only thing that can reach the app: port
        // 8080 is not published, so the request always arrives from inside the
        // compose network. The default trust list is loopback only, which would
        // drop the headers from exactly that address — hence the clear. Nothing
        // untrusted can reach this port to forge them.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders =
                ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        // Ten codes an hour that let nobody in, for one account and for one
        // address whatever accounts are behind it. A code is a handful of
        // characters, and the only way to learn one without being given it
        // is to be wrong about it many times.
        services.AddSingleton(_ => new JoinFailures(
            Setting(configuration, "JoinFailuresPerHour", 10),
            Setting(configuration, "JoinFailuresPerAddressPerHour", 10),
            TimeSpan.FromHours(1)));

        // Codes sent to the bot that bound nothing: five for one chat in a
        // quarter of an hour, twenty a minute for the whole bot. The bot reads
        // Telegram rather than taking requests, so none of the limits below
        // reach it, and a chat costs one Telegram account to make: the count
        // for the whole bot is what holds when many chats guess together.
        services.AddSingleton(provider => new Shifter.Application.Features.Telegram.TelegramLinkMisses(
            Setting(configuration, "TelegramLinkMissesPerChat", 5),
            Setting(configuration, "TelegramLinkMissesPerMinute", 20),
            provider.GetRequiredService<Shifter.Application.Common.Time.AppClock>()));

        services.AddRateLimiter(options =>
        {
            // 429 with a hint, in the same shape as every other error the API
            // produces, so the client can show it without a special case.
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (context, ct) => await RefuseAsync(
                context.HttpContext,
                context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan wait) ? wait : null,
                ct);

            // A burst big enough for a month view that fans out into several
            // parallel requests, refilled steadily after it. Configurable
            // because there is one thing that legitimately exceeds it — a
            // measurement writing years of days as fast as it can — and
            // because a deployment behind a shared address may need a
            // different number than one that is not.
            int burst = Setting(configuration, "ApiBurst", 120);
            int refill = Setting(configuration, "ApiPerPeriod", 30);

            // On every controller, and beside whatever a route asks for by
            // name rather than instead of it. The limiter reads one named
            // policy per route — the last one — so a general limit given by
            // name would be the only limit a route has. Held here, it is the
            // one every request passes before its own.
            // The board's photos are pictures, fetched by image tags with no
            // token, one or several to a card and fifty cards to a page, so
            // in the API's bucket they would spend it for everybody behind
            // one address and a refused picture stays a hole in its card.
            // They get a bucket of their own, by address, deep enough for a
            // venue's wifi full of people opening the board at once; the key
            // in the address is random, so the bucket guards only the work.
            int photoBurst = Setting(configuration, "PhotoBurst", 1000);
            int photoRefill = Setting(configuration, "PhotoPerPeriod", 300);

            var general = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                !IsApi(context)
                    ? RateLimitPartition.GetNoLimiter(Unlimited)
                    : PolicyOf(context) == PhotoPolicy
                        ? RateLimitPartition.GetTokenBucketLimiter(
                            $"{PhotoPolicy}:{Address(context)}",
                            _ => new TokenBucketRateLimiterOptions
                            {
                                TokenLimit = photoBurst,
                                TokensPerPeriod = photoRefill,
                                ReplenishmentPeriod = TimeSpan.FromSeconds(10),
                                QueueLimit = 0
                            })
                        : RateLimitPartition.GetTokenBucketLimiter(
                            ClientKey(context),
                            _ => new TokenBucketRateLimiterOptions
                            {
                                TokenLimit = burst,
                                TokensPerPeriod = refill,
                                ReplenishmentPeriod = TimeSpan.FromSeconds(10),
                                QueueLimit = 0
                            }));

            // An account is made in one request and is signed in at once, so
            // a limit counted per account is only as strong as the number of
            // accounts one caller can make. Where that matters — other
            // people's contacts and guessing invite codes — the address is
            // counted as well, with room for a few people sharing a network.
            int contactsPerAddress = Setting(configuration, "ContactPerAddressPerHour", 60);
            int joinsPerAddress = Setting(configuration, "JoinPerAddressPerHour", 30);
            int emailsPerAddress = Setting(configuration, "EmailPerAddressPerHour", 30);

            var byAddress = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                PolicyOf(context) switch
                {
                    ContactPolicy => RateLimitPartition.Get(
                        $"{ContactPolicy}:{Address(context)}",
                        _ => new WindowLimiter(contactsPerAddress, TimeSpan.FromHours(1))),
                    JoinPolicy => RateLimitPartition.Get(
                        $"{JoinPolicy}:{Address(context)}",
                        _ => new WindowLimiter(joinsPerAddress, TimeSpan.FromHours(1))),
                    EmailPolicy => RateLimitPartition.Get(
                        $"{EmailPolicy}:{Address(context)}",
                        _ => new WindowLimiter(emailsPerAddress, TimeSpan.FromHours(1))),
                    _ => RateLimitPartition.GetNoLimiter(Unlimited),
                });

            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(general, byAddress);

            void Window(
                string policy,
                string setting,
                int limit,
                TimeSpan window,
                Func<HttpContext, string>? key = null)
            {
                // Each can be set, so a test host is free to sign in more
                // often than a person does without the limit being switched
                // off for the hosts that test it.
                int allowed = Setting(configuration, setting, limit);

                options.AddPolicy(policy, context => RateLimitPartition.Get(
                    (key ?? LimitKey)(context),
                    _ => new WindowLimiter(allowed, window)));
            }

            // Ten attempts a minute: no real person types a password that
            // often, and it makes a dictionary run pointless. Per address
            // where anybody may knock, per account where the caller has
            // already said who they are.
            Window(AuthPolicy, "AuthPerMinute", 10, TimeSpan.FromMinutes(1));

            // Twenty an hour: answering twenty ads in an hour is already a
            // busy evening, and harvesting contacts at that rate is not.
            Window(ContactPolicy, "ContactPerHour", 20, TimeSpan.FromHours(1));

            Window(ClientErrorPolicy, "ClientErrorPerHour", 10, TimeSpan.FromHours(1));

            // A page that trips its policy reports on every load, and one
            // address is often a household or an office. Thirty an hour is
            // plenty to see what is being refused; past it nothing is lost
            // but repetition.
            Window(ContentPolicyPolicy, "ContentPolicyPerHour", 30, TimeSpan.FromHours(1));

            // Forty an hour for one account: a long conversation fits, a loop
            // spending money at the model does not.
            Window(AssistantPolicy, "AssistantPerHour", 40, TimeSpan.FromHours(1));

            // Counted apart from everything else. Every screen anybody opens
            // reports here, and reports without saying who is asking, so the
            // count is per address and a busy address is several people
            // moving about. Nobody is shown the refusal; past the limit the
            // counter of screens simply stops going up for a while.
            Window(SeenPolicy, "SeenPerHour", 120, TimeSpan.FromHours(1));

            // By link, not by address: a calendar service fetches from
            // addresses it shares between everybody who uses it, so one
            // address is a great many people and one link is one.
            Window(FeedPolicy, "FeedPerMinute", 10, TimeSpan.FromMinutes(1), FeedKey);

            // A code is six characters, and each wrong one costs an attempt.
            Window(JoinPolicy, "JoinPerHour", 10, TimeSpan.FromHours(1));

            // Ten an hour for one account. Nobody changes their address more
            // often than that, and an address taken by another account is
            // refused in so many words, so this is also how many addresses
            // an account can ask about. Counted per address as well, for all
            // the accounts behind it: an account costs one request to make.
            Window(EmailPolicy, "EmailPerHour", 10, TimeSpan.FromHours(1));

            // Ten bot codes an hour for one account. Each new one ends the one
            // before it, so a person needs one or two; past that it is
            // somebody collecting them.
            Window(TelegramPolicy, "TelegramCodesPerHour", 10, TimeSpan.FromHours(1));

            // Ten complaints or blocks an hour for one account: a person who
            // runs into a bad listing reports it and maybe two more like it.
            // Each counts once per thing anyway, and a new account's never
            // takes anything down on its own.
            Window(ReportPolicy, "ReportPerHour", 10, TimeSpan.FromHours(1));

            // Named so the bucket above can tell a photo apart; the limit
            // itself is that bucket's.
            options.AddPolicy(PhotoPolicy, _ => RateLimitPartition.GetNoLimiter(Unlimited));
        });

        string[] origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

        services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
        {
            // No origins configured means the SPA is served from this same
            // origin, which needs no CORS at all — so nothing is allowed rather
            // than everything.
            if (origins.Length == 0) return;

            policy
                .WithOrigins(origins)
                .AllowAnyHeader()
                .AllowAnyMethod();
        }));

        services.AddHealthChecks()
            .AddDbContextCheck<ShifterDbContext>("shifter-db")
            .AddDbContextCheck<TokensDbContext>("tokens-db");

        return services;
    }

    /// <summary>
    /// Holds the bodies on their way in to the budget, for the routes a
    /// controller answers. It goes after authorization, so a request nobody
    /// is going to read the body of sets nothing aside.
    /// </summary>
    public static IApplicationBuilder UseBodyBudget(this IApplicationBuilder app)
    {
        var budget = app.ApplicationServices.GetRequiredService<BodyBudget>();

        return app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            if (Counted(context) is not { } bytes)
            {
                await next(context);

                return;
            }

            using IDisposable? held = budget.Take(ClientKey(context), bytes);

            if (held is null)
            {
                await RefuseAsync(context, BodyWait, context.RequestAborted);

                return;
            }

            // The share is held for as long as the body takes to arrive, and
            // the server's own floor for a body is a few hundred bytes a
            // second: a large body sent at that pace would hold its share for
            // hours and keep everybody else's uploads waiting. One that is
            // counted is held to a pace any phone network keeps, and one that
            // falls below it is cut off and gives its share back.
            if (context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } pace)
                pace.MinDataRate = budget.Pace;

            await next(context);
        });
    }

    /// <summary>
    /// Counts the invite codes that let nobody in, and turns the caller away
    /// once there have been too many. It sits inside the limiter, so the
    /// general limit and the route's own are passed first, and it reads the
    /// answer rather than the request: whether a code was wrong is known only
    /// once the handler has looked.
    /// </summary>
    public static IApplicationBuilder UseJoinFailures(this IApplicationBuilder app)
    {
        var failures = app.ApplicationServices.GetRequiredService<JoinFailures>();

        return app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName != JoinPolicy)
            {
                await next(context);

                return;
            }

            string account = ClientKey(context);
            string address = Address(context);

            if (failures.Wait(account, address) is { } wait)
            {
                await RefuseAsync(context, wait, context.RequestAborted);

                return;
            }

            try
            {
                await next(context);
            }
            catch (Shifter.Application.Common.Exceptions.NotFoundException missing)
                when (missing is not Shifter.Application.Common.Exceptions.InviteCodeExpiredException)
            {
                failures.Count(account, address);

                throw;
            }
        });
    }

    /// <summary>How long a caller turned away for the bodies already on their way in is told to wait. Room comes back as each of those finishes, which is soon; nothing knows exactly when.</summary>
    private static readonly TimeSpan BodyWait = TimeSpan.FromSeconds(1);

    /// <summary>The bytes a request's body counts for, or null where it is not counted.</summary>
    private static long? Counted(HttpContext context)
    {
        if (!IsApi(context)) return null;

        long? declared = context.Request.ContentLength;

        bool carries = context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? declared > 0;

        if (!carries) return null;

        long most = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize
            ?? BodyBytes;

        // A body that does not say how long it is may be as long as its route
        // takes, and is counted as that.
        long bytes = declared ?? most;

        // Longer than its route takes: it is turned away for its size further
        // on, unread, and so has nothing to set aside.
        if (bytes > most) return null;

        return bytes > BodyBudget.CountedFrom ? bytes : null;
    }

    /// <summary>The refusal every limit here gives: 429 in the same shape as every other error the API produces, so the client can show it without a special case, and with the wait where one is known.</summary>
    private static Task RefuseAsync(HttpContext context, TimeSpan? wait, CancellationToken ct)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        if (wait is { } named)
        {
            // Rounded up: a wait of half a second written as zero reads as
            // "now", and now is when it was just refused.
            context.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(named.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        return Middlewares.ErrorEnvelope.WriteAsync(
            context,
            StatusCodes.Status429TooManyRequests,
            ErrorCodes.RateLimited,
            "Too many attempts. Wait a moment and try again.",
            ct);
    }

    /// <summary>A limit as configured, or the shipped one where nothing usable is. Blank, a word, nought and a negative all count as nothing: a variable left empty in a compose file is nobody choosing a number, a limit of nothing is a route switched off, and neither is something to refuse to start over or to do by accident.</summary>
    private static int Setting(IConfiguration configuration, string name, int shipped)
        => int.TryParse(
               configuration[$"RateLimits:{name}"],
               NumberStyles.None,
               CultureInfo.InvariantCulture,
               out int set)
           && set > 0
            ? set
            : shipped;

    /// <summary>One partition for everything the general limit leaves alone.</summary>
    private const string Unlimited = "unlimited";

    /// <summary>Whether a controller answers this. The health check has no token to present and is asked every few seconds, and the page shell is a file; neither was limited before and neither is now.</summary>
    private static bool IsApi(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is not null;

    /// <summary>The limit a route asks for by name, if any.</summary>
    private static string? PolicyOf(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

    /// <summary>Signed-in callers are limited per account, everyone else per address, so one busy office network does not…</summary>
    private static string ClientKey(HttpContext context)
    {
        string? user = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            : null;

        return user ?? Address(context);
    }

    /// <summary>Who a named limit counts a request against. On a route open to anybody that is the address, whatever token comes with the request: the token is not what lets the caller in there, so it is no reason to count them apart from the address they call from. A route that asks who is calling counts by account.</summary>
    private static string LimitKey(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            ? Address(context)
            : ClientKey(context);

    /// <summary>Where a request comes from, as the limits count it; the sign-in door counts it the same way.</summary>
    private static string Address(HttpContext context) => Shifter.Application.Common.Http.ClientAddress.Of(context);

    /// <summary>The link being read. Something too short or too long to be one is counted against whoever sent it instead.</summary>
    private static string FeedKey(HttpContext context)
        => context.Request.RouteValues["token"] is string { Length: >= 24 and <= 64 } token
            ? token
            : Address(context);
}
