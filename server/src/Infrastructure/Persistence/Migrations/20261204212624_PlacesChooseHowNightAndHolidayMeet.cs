using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlacesChooseHowNightAndHolidayMeet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Adding a column with a constant default is a catalogue change,
            // but it still waits for the table's lock; rather than queue the
            // site behind a write in flight it gives up after five seconds,
            // the migration rolls back and the deploy stops with the old
            // release still up. Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // False for every place already here, on purpose: until now the
            // holiday rate replaced the night rate on the hours they share,
            // and stacking them for an old place would raise its past nights
            // behind its owner's back. The owner switches it on; places made
            // from now on start with it on, set by the app.
            migrationBuilder.AddColumn<bool>(
                name: "PremiumsStack",
                table: "Locations",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PremiumsStack",
                table: "Locations");
        }
    }
}
