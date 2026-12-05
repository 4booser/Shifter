using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PeopleNamedByIdHaveKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Each key below takes a lock on its table and on the users while
            // it checks the rows; rather than queue the site behind a write in
            // flight they give up after five seconds, the migration rolls back
            // and the deploy stops with the old release still up. Running it
            // again is safe: the second time there is nothing left to clear.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // Rows it may remove: Teams, TelegramLinks, GigReviews, ShiftSwaps
            //
            // What the demonstration sweep left behind when it removed people
            // straight from the users table, cleared first: a single row
            // naming nobody would abort the key that comes after it, and with
            // it the deploy. A team whose owner is gone goes to the heir the
            // account delete would have chosen — a manager first, then
            // whoever has been in it longest — who is made a manager, as an
            // heir is.
            migrationBuilder.Sql("""
                WITH heirs AS (
                    SELECT DISTINCT ON (m."TeamId") m."TeamId", m."Id" AS "MemberId", m."UserId"
                    FROM "TeamMembers" m
                    JOIN "Teams" t ON t."Id" = m."TeamId"
                    WHERE NOT EXISTS (SELECT 1 FROM "Users" o WHERE o."Id" = t."OwnerUserId")
                      AND EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = m."UserId")
                    ORDER BY m."TeamId", m."IsManager" DESC, m."Id"
                ), handed AS (
                    UPDATE "Teams" t SET "OwnerUserId" = h."UserId"
                    FROM heirs h
                    WHERE t."Id" = h."TeamId"
                    RETURNING t."Id"
                )
                UPDATE "TeamMembers" m SET "IsManager" = TRUE
                FROM heirs h
                WHERE m."Id" = h."MemberId";
                """);

            // A team with nobody left in it goes, as it does when its last
            // person closes their account. Teams get no key of their own here:
            // a restricting one would fail the sweep the release before this
            // one still runs, in the minutes of the deploy and after any
            // rollback, on the first expired demonstration that owns a team.
            // The account delete hands teams on, and nothing else removes
            // people any more.
            migrationBuilder.Sql("""
                DELETE FROM "Teams" t
                WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = t."OwnerUserId");
                """);

            // A chat, a review or a swap naming somebody who is gone goes the
            // way the account delete takes them.
            migrationBuilder.Sql("""
                DELETE FROM "TelegramLinks" l
                WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = l."UserId");
                """);

            migrationBuilder.Sql("""
                DELETE FROM "GigReviews" r
                WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = r."AuthorUserId")
                   OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = r."TargetUserId");
                """);

            migrationBuilder.Sql("""
                DELETE FROM "ShiftSwaps" s
                WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = s."ProposerUserId")
                   OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = s."TargetUserId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_GigReviews_AuthorUserId",
                table: "GigReviews",
                column: "AuthorUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_GigReviews_Users_AuthorUserId",
                table: "GigReviews",
                column: "AuthorUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_GigReviews_Users_TargetUserId",
                table: "GigReviews",
                column: "TargetUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftSwaps_Users_ProposerUserId",
                table: "ShiftSwaps",
                column: "ProposerUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftSwaps_Users_TargetUserId",
                table: "ShiftSwaps",
                column: "TargetUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_TelegramLinks_Users_UserId",
                table: "TelegramLinks",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The rows cleared on the way up named nobody and stay gone; only
            // the keys and their indexes are taken back.
            migrationBuilder.DropForeignKey(
                name: "FK_GigReviews_Users_AuthorUserId",
                table: "GigReviews");

            migrationBuilder.DropForeignKey(
                name: "FK_GigReviews_Users_TargetUserId",
                table: "GigReviews");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftSwaps_Users_ProposerUserId",
                table: "ShiftSwaps");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftSwaps_Users_TargetUserId",
                table: "ShiftSwaps");

            migrationBuilder.DropForeignKey(
                name: "FK_TelegramLinks_Users_UserId",
                table: "TelegramLinks");

            migrationBuilder.DropIndex(
                name: "IX_GigReviews_AuthorUserId",
                table: "GigReviews");
        }
    }
}
