using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TelegramReadsOnWhereItStopped : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A new table, nothing moved: the release before this one keeps
            // the bot's place in its own memory and never looks here, and the
            // first process to poll after the deploy starts the row. No other
            // table is touched; the wait is bounded all the same, as in every
            // migration since the rule.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.CreateTable(
                name: "TelegramPositions",
                columns: table => new
                {
                    Bot = table.Column<long>(type: "bigint", nullable: false),
                    Next = table.Column<long>(type: "bigint", nullable: false),
                    TakenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelegramPositions", x => x.Bot);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The release this goes back to keeps the place in memory and
            // starts each process from nothing, as it always did: its first
            // poll may answer the last messages once more.
            // Rows it may remove: TelegramPositions
            migrationBuilder.DropTable(
                name: "TelegramPositions");
        }
    }
}
