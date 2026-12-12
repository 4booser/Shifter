using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Shifter.Api.Extensions;
using Shifter.Application.Common.Exceptions;
using Shifter.Infrastructure;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Api.Middlewares;

public class GlobalExceptionMiddleware
{
    /// <summary>The code for a write that met another one at the same moment; see <see cref="MetAnotherWrite"/>.</summary>
    public const string Concurrent = ErrorCodes.ConflictDuplicate;

    /// <summary>What the person is told when two writes met, in the words both clients translate.</summary>
    public const string ConcurrentMessage = "Something else changed this at the same moment. Reload and try again.";

    /// <summary>The code for a failure of the server's own, which the message only says in English.</summary>
    public const string ServerError = ErrorCodes.ServerError;

    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception exception)
        {
            await HandleExceptionAsync(context, exception);
        }
    }

    /// <summary>
    /// A write the database turned down because another got there first: a
    /// row with the same key was made a moment earlier, the row it pointed
    /// at was removed a moment earlier, or the row it read had moved by the
    /// time it wrote. Most writes check before they insert, and two at once
    /// both pass the check; the index or the key is the last word, and that
    /// word is a conflict to reload and retry, not a server failure.
    /// </summary>
    public static bool MetAnotherWrite(Exception? exception)
        => exception switch
        {
            DbUpdateConcurrencyException => true,
            DbUpdateException saving => MetAnotherWrite(saving.InnerException),

            // Bare, from a bulk update or delete, which no save wraps.
            PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation,
            } => true,

            _ => false,
        };

    /// <summary>
    /// Whether a write that met another one met the removal of the very
    /// account making it. Every row a person writes hangs off their account,
    /// by its own key or through a place, a day or a team that goes with the
    /// account, and the removal takes all of them away at once: the write
    /// then finds a key to nobody, or a row of the account's that is no
    /// longer there. A retry cannot bring the account back, so the answer is
    /// the one any request from an account that is gone gets, not a clash to
    /// reload and retry. The same goes for a clash a service caught and
    /// named itself, such as a day saved over a version that has moved: the
    /// day moved because it went with the account. Asked of the database
    /// itself rather than of the session gate, whose answers are a few seconds
    /// old: this is the moment they are most likely to be stale.
    /// </summary>
    /// <remarks>
    /// Only where the route is the account's own: a route anybody may call
    /// (registering, asking for a reset letter) is not answered for whatever
    /// token happens to ride along with it.
    /// </remarks>
    private static async Task<bool> CallerGoneAsync(HttpContext context)
    {
        if (context.User.FindUserId() is not int id) return false;

        if (context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
            return false;

        try
        {
            await using var scope = context.RequestServices
                .GetRequiredService<IServiceScopeFactory>()
                .CreateAsyncScope();

            // A database too slow to say is answered as the clash, and soon:
            // the person is already waiting on a write that failed.
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3));

            bool exists = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
                .AsNoTracking()
                .AnyAsync(user => user.Id == id, patience.Token);

            // The next request from it is turned away at the door, rather
            // than after a few seconds more of writes that cannot land.
            if (!exists) context.RequestServices.GetService<SessionGate>()?.ForgetUser(id);

            return !exists;
        }
        catch (Exception)
        {
            // Not knowing is not a reason to sign anybody out: the write is
            // answered as the clash it looked like.
            return false;
        }
    }

    /// <summary>
    /// Whether a log line is EF reporting a statement that another write
    /// beat, which it does at error level before anybody has had a chance to
    /// answer it. The answer is a 409 logged as a warning above, or a read
    /// again where the code expects the race; the database's own report of
    /// it is left out, and every other failure it reports stays an error.
    /// </summary>
    public static bool IsEfReportingAnotherWrite(Serilog.Events.LogEvent line)
        => line.Properties.TryGetValue("SourceContext", out var source)
            && source.ToString().StartsWith("\"Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            && MetAnotherWrite(line.Exception);

    private async Task HandleExceptionAsync(
        HttpContext context,
        Exception exception)
    {
        // A row of the account's own written for an account that is gone, or
        // any write that lost, or clash a service named, while the account
        // asking was being removed.
        bool gone = AccountGone.Is(exception)
            || ((MetAnotherWrite(exception) || exception is ConflictException) && await CallerGoneAsync(context));

        bool concurrent = !gone && MetAnotherWrite(exception);

        int statusCode = gone ? StatusCodes.Status401Unauthorized
            : concurrent ? StatusCodes.Status409Conflict : exception switch
        {
            ValidationException => StatusCodes.Status400BadRequest,
            UnauthorizedException => StatusCodes.Status401Unauthorized,
            ForbiddenException => StatusCodes.Status403Forbidden,
            NotFoundException => StatusCodes.Status404NotFound,
            ConflictException => StatusCodes.Status409Conflict,
            TooManyAttemptsException => StatusCodes.Status429TooManyRequests,
            UnavailableException => StatusCodes.Status503ServiceUnavailable,

            // The server's own verdict on a request it would not read: too
            // large, cut short, too slow in arriving. It comes with the
            // status that says which, and that is the answer to give.
            BadHttpRequestException refused => refused.StatusCode,

            System.ArgumentException => StatusCodes.Status400BadRequest,
            ArgNullException => StatusCodes.Status400BadRequest,

            _ => StatusCodes.Status500InternalServerError
        };

        if (statusCode == StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Unhandled exception occurred.");
        }
        else
        {
            _logger.LogWarning(exception, "Handled exception occurred.");
        }

        // The code is what lets a client answer in its own language; the
        // message stays as the fallback and the log's truth.
        string? code = gone ? ErrorCodes.AuthNoAccount
            : concurrent ? Concurrent
            : statusCode == StatusCodes.Status500InternalServerError ? ServerError
            : exception switch
        {
            UnauthorizedException coded => coded.Code,
            ValidationException coded => coded.Code,
            ConflictException coded => coded.Code,
            ForbiddenException coded => coded.Code,
            NotFoundException coded => coded.Code,
            UnavailableException coded => coded.Code,
            TooManyAttemptsException => ErrorCodes.AuthLocked,

            // Read by the server before any handler: the body was larger than
            // the route takes, or it never arrived whole.
            BadHttpRequestException => statusCode == StatusCodes.Status413PayloadTooLarge
                ? ErrorCodes.RequestTooLarge
                : statusCode == StatusCodes.Status400BadRequest ? ErrorCodes.RequestMalformed : ErrorEnvelope.CodeOf(statusCode),

            // Not yet given a code of its own: the message is all a client has.
            _ => null,
        };

        var response = new Answer(
            statusCode,
            ErrorEnvelope.Title(statusCode),
            code,
            concurrent || gone ? null : (exception as ConflictException)?.Count,
            // Neither the constraint nor the table: the database's own words
            // say more about the schema than about what happened.
            statusCode == StatusCodes.Status500InternalServerError
                ? "Internal server error."
                : gone ? AccountGone.Message
                : concurrent ? ConcurrentMessage : exception.Message);

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = statusCode;

        if (exception is TooManyAttemptsException tooMany)
            context.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(tooMany.RetryAfter.TotalSeconds)).ToString();

        string json = JsonSerializer.Serialize(response);

        await context.Response.WriteAsync(json);
    }

    /// <summary>
    /// The body of every refusal. The count — the number a coded refusal is
    /// about, for the client to decline — is left out where there is none,
    /// so every other refusal reads exactly as it did before it existed.
    /// </summary>
    private sealed record Answer(
        int status,
        string error,
        string? code,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? count,
        string message);
}
