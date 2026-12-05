using System.Text.Json;
using Shifter.Application.Common.Exceptions;

namespace Shifter.Api.Middlewares;

public class GlobalExceptionMiddleware
{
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

    private async Task HandleExceptionAsync(
        HttpContext context,
        Exception exception)
    {
        int statusCode = exception switch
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
        string? code = exception switch
        {
            UnauthorizedException coded => coded.Code,
            ValidationException coded => coded.Code,
            ConflictException coded => coded.Code,
            UnavailableException coded => coded.Code,
            TooManyAttemptsException => "auth.locked",
            _ => null,
        };

        var response = new
        {
            status = statusCode,
            error = GetErrorTitle(statusCode),
            code,
            message = statusCode == StatusCodes.Status500InternalServerError
                ? "Internal server error."
                : exception.Message
        };

        context.Response.ContentType = "application/json";
        context.Response.StatusCode = statusCode;

        if (exception is TooManyAttemptsException tooMany)
            context.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(tooMany.RetryAfter.TotalSeconds)).ToString();

        string json = JsonSerializer.Serialize(response);

        await context.Response.WriteAsync(json);
    }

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