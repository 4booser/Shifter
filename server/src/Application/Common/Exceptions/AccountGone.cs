using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace Shifter.Application.Common.Exceptions;

/// <summary>
/// An account removed between the moment a request read it and the moment the
/// request wrote a row of its own for it: a session, a sign-in ticket, a
/// Telegram link code, a photo count. Those rows hang off <c>Users</c> by a key
/// that cascades, so the database turns the write down. It is the same answer
/// as for any request from an account that is gone, not a clash to retry: no
/// retry will bring the account back.
///
/// The keys named here are the ones whose writers turn the refusal down
/// themselves: at the door, before anybody is signed in and the account is
/// known only by the row being written, and in the photo count and the bot's
/// link code. Any other write from a signed-in account that lost to its
/// removal is answered the same way by the server's error handling, which
/// asks whether the account asking is still there.
/// </summary>
public static class AccountGone
{
    public const string Message = "This account no longer exists.";

    /// <summary>The keys from an account's own short-lived rows to the account, by the names the migrations gave them.</summary>
    private static readonly HashSet<string> OwnKeys = new(StringComparer.Ordinal)
    {
        "FK_Tokens_Users_UserId",
        "FK_SignInTickets_Users_UserId",
        "FK_TelegramLinkCodes_Users_UserId",
        "FK_PhotoReadings_Users_UserId",
    };

    public static UnauthorizedException Refusal() => new(Message, ErrorCodes.AuthNoAccount);

    /// <summary>Whether the database turned a write down because the account its row belongs to is no longer there.</summary>
    public static bool Is(Exception? exception)
        => exception switch
        {
            DbUpdateException saving => Is(saving.InnerException),
            PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } refused
                => refused.ConstraintName is { } key && OwnKeys.Contains(key),
            _ => false,
        };
}
