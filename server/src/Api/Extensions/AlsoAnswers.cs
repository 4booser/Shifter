using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.SwaggerGen;

namespace Shifter.Api.Extensions;

/// <summary>
/// An action whose success comes in more than one shape: the type of its <c>ActionResult&lt;T&gt;</c> is the usual
/// one, and each type named here is another the same status may carry. Sign-in answers tokens, or the ticket for a
/// code when a second factor is on; the API description says both, so a client's types know the second exists.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AlsoAnswersAttribute(params Type[] types) : Attribute
{
    public IReadOnlyList<Type> Types { get; } = types;
}

/// <summary>
/// Writes an <see cref="AlsoAnswersAttribute"/> into the description: the success response's schema becomes one of
/// the declared type and the others, each a schema of its own under components that the clients' types are
/// generated from.
/// </summary>
public sealed class AlsoAnswersFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var also = context.MethodInfo.GetCustomAttributes(typeof(AlsoAnswersAttribute), false)
            .Cast<AlsoAnswersAttribute>()
            .SingleOrDefault();

        if (also is null) return;

        var success = operation.Responses?
            .Where(response => response.Key.StartsWith('2'))
            .Select(response => response.Value)
            .SingleOrDefault(response => response.Content is { Count: > 0 })
            ?? throw new InvalidOperationException(
                $"{context.MethodInfo.DeclaringType?.Name}.{context.MethodInfo.Name} names other answers but declares no typed one.");

        var others = also.Types
            .Select(type => context.SchemaGenerator.GenerateSchema(type, context.SchemaRepository))
            .ToList();

        foreach (var content in success.Content!.Values)
        {
            if (content.Schema is null) continue;

            content.Schema = new OpenApiSchema { OneOf = [content.Schema, .. others] };
        }
    }
}
