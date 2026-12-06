using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeviceTokensKnowTheirInstall : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Only an addition: a column every existing phone leaves empty,
            // which is what a row from before the app sent a secret is meant
            // to be, and which the old release never reads. Adding it waits
            // for the table's lock no longer than five seconds; past that the
            // migration rolls back and the deploy stops with the old release
            // still up. Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<string>(
                name: "InstallSecretHash",
                table: "DeviceTokens",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InstallSecretHash",
                table: "DeviceTokens");
        }
    }
}
