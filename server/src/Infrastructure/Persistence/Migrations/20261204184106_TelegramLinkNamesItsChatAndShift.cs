using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TelegramLinkNamesItsChatAndShift : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one keeps answering the bot while this
            // runs; rather than queue behind a lock it cannot get, the
            // migration gives up after five seconds and the deploy stops with
            // the old release still up.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // Both nullable, and null is what every chat bound until now has:
            // its name was never asked for, and a «начал» it holds was said
            // before the bot asked which shift it was, which «закончил» still
            // files under the one template where there is one. The old
            // release never reads either column.
            migrationBuilder.AddColumn<string>(
                name: "ChatName",
                table: "TelegramLinks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShiftId",
                table: "TelegramLinks",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.DropColumn(
                name: "ChatName",
                table: "TelegramLinks");

            migrationBuilder.DropColumn(
                name: "ShiftId",
                table: "TelegramLinks");
        }
    }
}
