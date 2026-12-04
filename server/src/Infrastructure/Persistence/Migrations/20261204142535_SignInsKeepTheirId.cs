using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SignInsKeepTheirId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A default drawn per row rewrites the table under a lock every
            // refresh waits behind, and the release before this one is still
            // signing people in while this runs. The table is small, so the
            // rewrite is short; if it cannot get the lock in five seconds it
            // gives up, the migration rolls back and the deploy stops with
            // the old release still up. Running it again is safe.
            //
            // Each existing row becomes a sign-in of its own. The previous
            // release keeps inserting rows without naming the column, and
            // those get one of their own the same way.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                table: "Tokens",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.CreateIndex(
                name: "IX_Tokens_ExpiresAt",
                table: "Tokens",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_Tokens_SessionId",
                table: "Tokens",
                column: "SessionId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.DropIndex(
                name: "IX_Tokens_ExpiresAt",
                table: "Tokens");

            migrationBuilder.DropIndex(
                name: "IX_Tokens_SessionId",
                table: "Tokens");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "Tokens");
        }
    }
}
