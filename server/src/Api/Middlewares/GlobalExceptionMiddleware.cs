using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Shifter.Application.Common.Exceptions;

namespace Shifter.Api.Middlewares;

public class GlobalExceptionMiddleware
{
    /// <summary>The code for a write that met another one at the same moment; see <see cref="MetAnotherWrite"/>.</summary>
    public const string Concurrent = "conflict.duplicate";

    /// <summary>What the person is told when two writes met, in the words both clients translate.</summary>
    public const string ConcurrentMessage = "Something else changed this at the same moment. Reload and try again.";

    /// <summary>The code for a failure of the server's own, which the message only says in English.</summary>
    public const string ServerError = "server.error";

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
        bool concurrent = MetAnotherWrite(exception);

        int statusCode = concurrent ? StatusCodes.Status409Conflict : exception switch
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
        string? code = concurrent ? Concurrent
            : statusCode == StatusCodes.Status500InternalServerError ? ServerError
            : exception switch
        {
            UnauthorizedException coded => coded.Code,
            ValidationException coded => coded.Code,
            ConflictException coded => coded.Code,
            ForbiddenException coded => coded.Code,
            UnavailableException coded => coded.Code,
            TooManyAttemptsException => "auth.locked",
            _ => null,
        };

        var response = new Answer(
            statusCode,
            GetErrorTitle(statusCode),
            code,
            concurrent ? null : (exception as ConflictException)?.Count,
            // Neither the constraint nor the table: the database's own words
            // say more about the schema than about what happened.
            statusCode == StatusCodes.Status500InternalServerError
                ? "Internal server error."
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

    private static string GetErrorTitle(int statusCode)
    {
        return statusCode switch
        {
            StatusCodes.Status400BadRequest => "Bad Request",
            StatusCodes.Status401Unauthorized => "Unauthorized",
            StatusCodes.Status403Forbidden => "Forbidden",
            StatusCodes.Status404NotFound => "Not Found",
            StatusCodes.Status409Conflict => "Conflict",
            StatusCodes.Status413PayloadTooLarge => "Payload Too Large",
            StatusCodes.Status429TooManyRequests => "Too Many Requests",
            StatusCodes.Status500InternalServerError => "Internal Server Error",
            StatusCodes.Status503ServiceUnavailable => "Service Unavailable",
            _ => "Error"
        };
    }
}