namespace Shifter.Application.Common.Exceptions;

/// <summary>
/// An outside service this request depends on did not answer, or answered that it could not: nothing is wrong with
/// what was sent, and the same request a little later may well go through. Answered with 503.
/// </summary>
public class UnavailableException : Exception
{
    /// <summary>Machine-readable name for the client's dictionary; see UnauthorizedException.</summary>
    public string? Code { get; }

    public UnavailableException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }
}
