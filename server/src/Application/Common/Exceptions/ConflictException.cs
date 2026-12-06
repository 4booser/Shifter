namespace Shifter.Application.Common.Exceptions;

public class ConflictException : Exception
{
    /// <summary>Machine-readable name for the client's dictionary; see UnauthorizedException.</summary>
    public string? Code { get; }

    /// <summary>
    /// The number the refusal is about, where it has one («3 shifts still use
    /// this place»). Sent as a field of its own, because a number inside the
    /// message cannot be looked up in a dictionary or declined by a client.
    /// </summary>
    public int? Count { get; }

    public ConflictException(string message, string? code = null, int? count = null)
        : base(message)
    {
        Code = code;
        Count = count;
    }
}
