using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PeopleHoldMorePositions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only added, nothing moved. A person's main position stays where it
            // is, on RosterPeople.RosterPositionId, which the release before this
            // one reads and writes, so a person with one position is the same row
            // before and after; the table holds only the positions besides it,
            // and starts empty. A shift's position is null for the main one,
            // which is what every existing row is. The foreign keys check rows
            // under a lock, bounded as in every migration since the rule.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<int>(
                name: "RosterPositionId",
                table: "RosterShifts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RosterPersonPositions",
                columns: table => new
                {
                    RosterPersonId = table.Column<int>(type: "integer", nullable: false),
                    RosterPositionId = table.Column<int>(type: "integer", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RosterPersonPositions", x => new { x.RosterPersonId, x.RosterPositionId });
                    table.ForeignKey(
                        name: "FK_RosterPersonPositions_RosterPeople_RosterPersonId",
                        column: x => x.RosterPersonId,
                        principalTable: "RosterPeople",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RosterPersonPositions_RosterPositions_RosterPositionId",
                        column: x => x.RosterPositionId,
                        principalTable: "RosterPositions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RosterShifts_RosterPositionId",
                table: "RosterShifts",
                column: "RosterPositionId");

            migrationBuilder.CreateIndex(
                name: "IX_RosterPersonPositions_RosterPositionId",
                table: "RosterPersonPositions",
                column: "RosterPositionId");

            migrationBuilder.AddForeignKey(
                name: "FK_RosterShifts_RosterPositions_RosterPositionId",
                table: "RosterShifts",
                column: "RosterPositionId",
                principalTable: "RosterPositions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The release this goes back to knows one position a person: the
            // main one, untouched here. The others and the position a shift
            // was worked at go; the shifts stay, at their hours.
            // Rows it may remove: RosterPersonPositions
            migrationBuilder.DropForeignKey(
                name: "FK_RosterShifts_RosterPositions_RosterPositionId",
                table: "RosterShifts");

            migrationBuilder.DropTable(
                name: "RosterPersonPositions");

            migrationBuilder.DropIndex(
                name: "IX_RosterShifts_RosterPositionId",
                table: "RosterShifts");

            migrationBuilder.DropColumn(
                name: "RosterPositionId",
                table: "RosterShifts");
        }
    }
}
