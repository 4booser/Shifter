using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BriefKeepsItsForecast : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one keeps serving while this runs and
            // reads DailyBriefs on every dashboard. Rather than queue it behind
            // a lock it cannot get, the migration gives up after five seconds
            // and the deploy stops with the old release still up.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The old release never reads the column, so it is safe to add
            // first. A constant default is written into the catalogue, not
            // into every row. Briefs written before it hold 0, which no
            // forecast matches, so each is written once more with the forecast
            // the new rule gives, and from then on only when that changes.
            migrationBuilder.AddColumn<decimal>(
                name: "ProjectedAtWriting",
                table: "DailyBriefs",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.DropColumn(
                name: "ProjectedAtWriting",
                table: "DailyBriefs");
        }
    }
}
