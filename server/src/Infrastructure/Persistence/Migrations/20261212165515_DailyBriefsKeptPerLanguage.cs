using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DailyBriefsKeptPerLanguage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs and
            // writes briefs as it goes. Building an index stops those writes
            // for a moment; rather than queue behind a lock it cannot get, it
            // gives up after five seconds and the deploy stops with the old
            // release still up. Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The wider key goes in before the narrow one comes out, so no
            // moment passes with a day open to two briefs in one language.
            // Every row the old key allowed the new one allows too: nothing
            // is removed. The release before this one still clears a day's
            // brief in the other language before it writes its own, which
            // the wider key does not mind.
            migrationBuilder.CreateIndex(
                name: "IX_DailyBriefs_UserId_Date_Language",
                table: "DailyBriefs",
                columns: new[] { "UserId", "Date", "Language" },
                unique: true);

            migrationBuilder.DropIndex(
                name: "IX_DailyBriefs_UserId_Date",
                table: "DailyBriefs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // Rows it may remove: DailyBriefs
            //
            // The release this goes back to keeps one brief per person per
            // day, so a day read in two languages keeps the one written last
            // and the other goes. A brief is today's words about today's
            // money: the one that goes is written again, in its language, the
            // next time that day is asked for in it. The table is held still
            // from here to the narrow key: the release being left keeps
            // writing briefs in both languages meanwhile, and one written
            // between the clearing and the key would stop the key.
            migrationBuilder.Sql("""
                LOCK TABLE "DailyBriefs" IN SHARE ROW EXCLUSIVE MODE;

                DELETE FROM "DailyBriefs" AS older
                USING "DailyBriefs" AS newer
                WHERE older."UserId" = newer."UserId"
                  AND older."Date" = newer."Date"
                  AND older."Id" < newer."Id";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_DailyBriefs_UserId_Date",
                table: "DailyBriefs",
                columns: new[] { "UserId", "Date" },
                unique: true);

            migrationBuilder.DropIndex(
                name: "IX_DailyBriefs_UserId_Date_Language",
                table: "DailyBriefs");
        }
    }
}
