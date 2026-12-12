namespace Shifter.Application.Common.Exceptions;

/// <summary>A team's code past its week. Answered exactly as a code that never existed; told apart only so that a code which was once right is not counted as a guess.</summary>
public sealed class InviteCodeExpiredException : NotFoundException
{
    public InviteCodeExpiredException()
        : base("No team with that code.", ErrorCodes.TeamCodeUnknown)
    {
    }
}
