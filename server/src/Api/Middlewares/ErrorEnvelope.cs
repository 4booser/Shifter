using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using Shifter.Application.Common.Exceptions;

namespace Shifter.Api.Middlewares;

/// <summary>
/// The one body every refusal under <c>/shifter/</c> is answered with, <c>{status, error, code, message}</c>,
/// whoever does the refusing: a handler's exception, the bearer check, the rate limiter, or the routing that found
/// nothing to run.
/// </summary>
public static class ErrorEnvelope
{
    /// <summary>The words <c>error</c> carries for a status: the same wherever the refusal came from.</summary>
    public static string Title(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "Bad Request",
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        StatusCodes.Status404NotFound => "Not Found",
        StatusCodes.Status405MethodNotAllowed => "Method Not Allowed",
        StatusCodes.Status409Conflict => "Conflict",
        StatusCodes.Status413PayloadTooLarge => "Payload Too Large",
        StatusCodes.Status429TooManyRequests => "Too Many Requests",
        StatusCodes.Status500InternalServerError => "Internal Server Error",
        StatusCodes.Status503ServiceUnavailable => "Service Unavailable",
        _ => "Error",
    };

    /// <summary>The code for a refusal that says nothing but its status: a bare <c>NotFound()</c> from a controller,
    /// or a status somebody set without a body.</summary>
    public static string CodeOf(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => ErrorCodes.AuthRequired,
        StatusCodes.Status403Forbidden => ErrorCodes.AuthForbidden,
        StatusCodes.Status404NotFound => ErrorCodes.RequestNotFound,
        StatusCodes.Status405MethodNotAllowed => ErrorCodes.RouteMethod,
        StatusCodes.Status409Conflict => ErrorCodes.RequestConflict,
        StatusCodes.Status413PayloadTooLarge => ErrorCodes.RequestTooLarge,
        StatusCodes.Status429TooManyRequests => ErrorCodes.RateLimited,
        >= 500 => ErrorCodes.ServerError,
        _ => ErrorCodes.RequestInvalid,
    };

    public static Task WriteAsync(HttpContext context, int status, string? code, string message, CancellationToken ct = default)
    {
        context.Response.StatusCode = status;

        return context.Response.WriteAsJsonAsync(new { status, error = Title(status), code, message }, ct);
    }

    /// <summary>
    /// Gives the refusals that leave the response empty a body like any other: an address under the API that no
    /// route answers, a method a route does not take, and a status a controller returned bare. Everything outside
    /// <c>/shifter/</c> keeps its own answer: the app's pages, the public pages under <c>/g/</c> and <c>/r/</c>.
    /// </summary>
    public static IApplicationBuilder UseErrorEnvelopeForEmptyRefusals(this IApplicationBuilder app)
        => app.UseStatusCodePages(async pages =>
        {
            var context = pages.HttpContext;

            if (!context.Request.Path.StartsWithSegments("/shifter")) return;

            int status = context.Response.StatusCode;

            var (code, message) = status switch
            {
                StatusCodes.Status404NotFound when context.GetEndpoint() is null
                    => (ErrorCodes.RouteUnknown, "No such address in the API."),
                StatusCodes.Status405MethodNotAllowed
                    => (ErrorCodes.RouteMethod, "This address does not take that method."),
                _ => (CodeOf(status), Title(status)),
            };

            await WriteAsync(context, status, code, message, context.RequestAborted);
        });
}

/// <summary>
/// A body the action asked for that did not arrive as JSON of the shape it takes: cut off, not JSON at all, a
/// field of the wrong type, or nothing where something is required. Without this the action ran with no body,
/// and the handler's first look inside it failed as the server's own fault (a 500 and an error in the log) or,
/// worse, as a reasonable-sounding refusal about a field nobody left out.
/// </summary>
/// <remarks>A body the action declares optional may still be absent: the parameter is null and nothing in the
/// model state complains, so the action runs as it always did.</remarks>
public sealed class MalformedBodyFilter : IActionFilter
{
    public const string Message = "The request body is not valid JSON.";

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ModelState.IsValid) return;

        foreach (var parameter in context.ActionDescriptor.Parameters)
        {
            if (parameter.BindingInfo?.BindingSource != BindingSource.Body) continue;

            if (context.ActionArguments.TryGetValue(parameter.Name, out var value) && value is not null) continue;

            throw new ValidationException(Message, ErrorCodes.RequestMalformed);
        }
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }
}
