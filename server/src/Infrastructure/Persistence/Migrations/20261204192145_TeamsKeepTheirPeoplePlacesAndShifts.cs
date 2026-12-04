using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeamsKeepTheirPeoplePlacesAndShifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Everything here only adds: a nullable column, a new table, three
            // indexes and two foreign keys. Each takes a lock, and rather than
            // queue the site behind a write in flight it gives up after five
            // seconds, the migration rolls back and the deploy stops with the
            // old release still up. Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // Nothing may take a shift off a calendar, or point an offer at
            // one, between the tidying below and the key that keeps it tidy:
            // the key would refuse a row left dangling in between. Held to
            // the end of this migration, which is short.
            migrationBuilder.Sql(
                "LOCK TABLE \"DayShifts\", \"CoverOffers\" IN SHARE ROW EXCLUSIVE MODE;");

            // An open offer to take a shift that is no longer on any calendar
            // can only ever be refused; it goes, as the key below will make
            // such offers go from now on. An accepted one points at nothing
            // already and is not touched.
            migrationBuilder.Sql("""
                DELETE FROM "CoverOffers" AS offer
                WHERE offer."DayShiftId" IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM "DayShifts" AS entry WHERE entry."Id" = offer."DayShiftId");
                """);

            // A swap still waiting on a shift that has gone can never be
            // agreed to: it is called off (3), the way reading the list calls
            // one off. Swaps get no key — a yes reads both shifts afresh and
            // refuses one that is gone — so nothing else about them changes.
            migrationBuilder.Sql("""
                UPDATE "ShiftSwaps" AS swap
                SET "Status" = 3, "RespondedAt" = now()
                WHERE swap."Status" = 0
                  AND (swap."ProposerDayShiftId" IS NULL
                    OR swap."TargetDayShiftId" IS NULL
                    OR NOT EXISTS (SELECT 1 FROM "DayShifts" AS entry WHERE entry."Id" = swap."ProposerDayShiftId")
                    OR NOT EXISTS (SELECT 1 FROM "DayShifts" AS entry WHERE entry."Id" = swap."TargetDayShiftId"));

                """);

            migrationBuilder.AddColumn<int>(
                name: "LocationId",
                table: "TeamMembers",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TeamFormerMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TeamId = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    LeftAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TeamFormerMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TeamFormerMembers_Teams_TeamId",
                        column: x => x.TeamId,
                        principalTable: "Teams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TeamFormerMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TeamMembers_LocationId",
                table: "TeamMembers",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_TeamFormerMembers_TeamId_UserId",
                table: "TeamFormerMembers",
                columns: new[] { "TeamId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TeamFormerMembers_UserId",
                table: "TeamFormerMembers",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_CoverOffers_DayShifts_DayShiftId",
                table: "CoverOffers",
                column: "DayShiftId",
                principalTable: "DayShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_TeamMembers_Locations_LocationId",
                table: "TeamMembers",
                column: "LocationId",
                principalTable: "Locations",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CoverOffers_DayShifts_DayShiftId",
                table: "CoverOffers");

            migrationBuilder.DropForeignKey(
                name: "FK_TeamMembers_Locations_LocationId",
                table: "TeamMembers");

            migrationBuilder.DropTable(
                name: "TeamFormerMembers");

            migrationBuilder.DropIndex(
                name: "IX_TeamMembers_LocationId",
                table: "TeamMembers");

            migrationBuilder.DropColumn(
                name: "LocationId",
                table: "TeamMembers");
        }
    }
}
