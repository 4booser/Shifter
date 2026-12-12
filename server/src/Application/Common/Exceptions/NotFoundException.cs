namespace Shifter.Application.Common.Exceptions;

public class NotFoundException : Exception
{
    /// <summary>Machine-readable name for the client's dictionary; see <see cref="ErrorCodes"/>.</summary>
    public string? Code { get; }

    public NotFoundException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }
}
