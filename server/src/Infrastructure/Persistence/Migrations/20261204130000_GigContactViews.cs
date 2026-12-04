using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GigContactViews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs. A
            // new table costs nothing by itself, but its two foreign keys each
            // take a lock on the table they point at, Users among them, and
            // that lock waits behind any write still in flight there while
            // everything that comes after waits behind it. Rather than queue
            // the site, it gives up after five seconds, the migration rolls
            // back, and the deploy stops with the old release still up.
            // Running it again is safe.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.CreateTable(
                name: "GigContactViews",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SeekerId = table.Column<int>(type: "integer", nullable: false),
                    ViewerUserId = table.Column<int>(type: "integer", nullable: false),
                    ViewedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GigContactViews", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GigContactViews_GigSeekers_SeekerId",
                        column: x => x.SeekerId,
                        principalTable: "GigSeekers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GigContactViews_Users_ViewerUserId",
                        column: x => x.ViewerUserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GigContactViews_SeekerId_ViewedAt",
                table: "GigContactViews",
                columns: new[] { "SeekerId", "ViewedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GigContactViews_ViewerUserId",
                table: "GigContactViews",
                column: "ViewerUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The same two locks on the way down, for the same reason.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            migrationBuilder.DropTable(
                name: "GigContactViews");
        }
    }
}
