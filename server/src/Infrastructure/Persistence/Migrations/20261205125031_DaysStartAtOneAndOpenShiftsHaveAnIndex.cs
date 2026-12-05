using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DaysStartAtOneAndOpenShiftsHaveAnIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // An update across the days and an index on the placements; rather
            // than queue the site behind a write in flight they give up after
            // five seconds, and the deploy stops with the old release still
            // up. Running it again is safe: the update finds nothing left at
            // zero the second time, and the index is built afresh.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // No row reads as version zero, so a screen holding a date as
            // empty saves it with zero, and a day that really was at zero let
            // that save through without a word: a day coloured before a colour
            // moved the version, or brought in by an import from before every
            // new day started at one, was buried whole by a screen that had
            // never seen it. Every day the app makes starts at one now; these
            // are the ones made before that.
            migrationBuilder.Sql("""UPDATE "Days" SET "Version" = 1 WHERE "Version" = 0;""");

            // Small to keep, a few weeks of plans rather than the history, but
            // built by reading every placement there is, and a plain build
            // holds off every save of a day for as long as that takes. Built
            // beside the writes instead, outside the transaction, so it waits
            // for its locks in a session setting of its own. A build cut short
            // leaves an invalid index behind, which the drop clears on the
            // next run.
            migrationBuilder.Sql("SET lock_timeout = '5s';", suppressTransaction: true);
            migrationBuilder.Sql("""DROP INDEX CONCURRENTLY IF EXISTS "IX_DayShifts_Open";""", suppressTransaction: true);
            migrationBuilder.Sql(
                """
                CREATE INDEX CONCURRENTLY "IX_DayShifts_Open" ON "DayShifts" ("DayId")
                WHERE NOT "Worked" AND NOT "NeedsCover" AND "AutoClosedAtUtc" IS NULL;
                """,
                suppressTransaction: true);
            migrationBuilder.Sql("RESET lock_timeout;", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The days moved to one stay there: one is what every day the app
            // makes starts at, and an older release reads it the same way.
            migrationBuilder.DropIndex(
                name: "IX_DayShifts_Open",
                table: "DayShifts");
        }
    }
}
