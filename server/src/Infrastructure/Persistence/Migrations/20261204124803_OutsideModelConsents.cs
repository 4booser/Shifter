using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutsideModelConsents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs, and
            // every request reads Users. Adding a column takes an exclusive lock
            // on the table for a moment; rather than queue the whole site behind
            // a lock it cannot get, it gives up after five seconds, the migration
            // rolls back, and the deploy stops with the old release still up.
            // Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // Both start switched off, for the accounts already here as much as
            // for new ones: nothing about a person goes to an outside service
            // until that person has said it may. A constant default is written
            // into the catalogue, not into every row, so the table is not
            // rewritten.
            migrationBuilder.AddColumn<bool>(
                name: "ModelWording",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "PhotoReading",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ModelWording",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "PhotoReading",
                table: "Users");
        }
    }
}
