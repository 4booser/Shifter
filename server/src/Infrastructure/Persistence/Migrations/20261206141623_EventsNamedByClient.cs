using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EventsNamedByClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Only an addition: a column every existing event leaves empty, and
            // a unique index that skips the empty ones, so no row there now can
            // break it. Building the index holds writes to the events for a
            // moment; rather than queue the calendar behind a write in flight it
            // gives up after five seconds, the migration rolls back and the
            // deploy stops with the old release still up. Running it again is
            // safe. The old release never reads the column.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<Guid>(
                name: "ClientId",
                table: "Events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Events_UserId_ClientId",
                table: "Events",
                columns: new[] { "UserId", "ClientId" },
                unique: true,
                filter: "\"ClientId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Events_UserId_ClientId",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "Events");
        }
    }
}
