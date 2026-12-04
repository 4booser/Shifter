using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TelegramLinksOnlyInPrivateChats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs;
            // rather than hold the bot's lookups behind a lock it cannot get,
            // the migration gives up after five seconds and the deploy stops
            // with the old release still up. Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The bot answers only a chat with one person now. A link made
            // before that from a group, whose chat id Telegram numbers below
            // zero, would keep pointing an account at a chat everybody in the
            // group reads; the bot no longer answers it, and the account's
            // page would go on saying a chat is bound. Its owner binds their
            // own chat with a fresh code. The model is unchanged: this only
            // removes rows.
            migrationBuilder.Sql("""DELETE FROM "TelegramLinks" WHERE "ChatId" < 0;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to put back: the links removed are not kept anywhere.
        }
    }
}
