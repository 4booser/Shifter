namespace Shifter.Domain.Payroll;

/// <summary>Currency codes as the money rules compare them.</summary>
public static class Currencies
{
    /// <summary>The app's own currency, and the one a place or a payment with none set is paid in.</summary>
    public const string Hryvnia = "UAH";

    /// <summary>A code as written, trimmed and upper-cased; empty where none was set.</summary>
    public static string Code(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();
}
