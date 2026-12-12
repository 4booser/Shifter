using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GigPhotosApartFromListings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs. The
            // new table's foreign key takes a lock on GigListings that lets the
            // board be read but not written, and holds it to the end, through
            // the copying below: a listing posted meanwhile waits until the
            // photos are copied. Rather than queue behind a lock it cannot
            // get, it gives up after five seconds and the deploy stops with the
            // old release still up.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // PhotosJson stays: the model no longer maps it, but the release
            // before this one reads it until the new one replaces it, and it
            // is the copy a rollback would show. See LegacyGigPhotos.
            migrationBuilder.CreateTable(
                name: "GigPhotos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ListingId = table.Column<int>(type: "integer", nullable: false),
                    Key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    Data = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GigPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GigPhotos_GigListings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "GigListings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GigPhotos_Key",
                table: "GigPhotos",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GigPhotos_ListingId_Position",
                table: "GigPhotos",
                columns: new[] { "ListingId", "Position" });

            migrationBuilder.Sql(Shifter.Infrastructure.Persistence.LegacyGigPhotos.CopySql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // The release this goes back to reads photos from the listing's
            // own column, which still holds what was there before. Listings
            // posted or edited since have theirs only in the table about to
            // go, so each listing's set is written back into the column first,
            // in order, as the data URLs that release kept there.
            // Rows it may remove: GigPhotos
            migrationBuilder.Sql(Shifter.Infrastructure.Persistence.LegacyGigPhotos.CopyBackSql);

            migrationBuilder.DropTable(
                name: "GigPhotos");
        }
    }
}
