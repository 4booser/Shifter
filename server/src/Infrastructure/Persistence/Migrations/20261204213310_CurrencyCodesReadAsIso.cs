using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shifter.src.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CurrencyCodesReadAsIso : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The release before this one is still serving while this runs.
            // Two row updates on two tables; rather than queue the site behind
            // a write in flight they give up after five seconds, the migration
            // rolls back and the deploy stops with the old release still up.
            // Running it again is safe: every update below finds nothing left
            // to change the second time.
            migrationBuilder.Sql("SET LOCAL lock_timeout = '5s';");

            // A code is compared trimmed and upper-cased everywhere, but not
            // everywhere it is read: a place saved as " pln" before codes were
            // checked was its own currency in some totals and zloty in others.
            // Only the Latin letters change case here, whatever the database's
            // locale, so nothing but stray spaces and lower-case ISO codes moves.
            foreach (var table in new[] { "Locations", "Payouts" })
            {
                migrationBuilder.Sql($$"""
                    UPDATE "{{table}}"
                    SET "Currency" = upper(btrim("Currency"))
                    WHERE "Currency" ~ '^ *[A-Za-z]{3} *$'
                      AND "Currency" <> upper(btrim("Currency"));
                    """);

                // The hryvnia written the way people say it, from before codes
                // were checked: «ГРН», «грн.», or «GRN» in Latin letters. None
                // is a currency anywhere else, so there is nothing else it can
                // mean; left alone it was a currency without a rate, and its
                // money was missing from every converted total. Spelled out
                // rather than case-folded: how upper() treats Cyrillic depends
                // on the database's locale.
                migrationBuilder.Sql($$"""
                    UPDATE "{{table}}"
                    SET "Currency" = 'UAH'
                    WHERE rtrim(btrim("Currency"), '.') IN (
                        'ГРН', 'грн', 'Грн', 'гРН', 'ГРн', 'грН', 'ГрН', 'гРн',
                        'GRN', 'grn', 'Grn', 'gRN', 'GRn', 'grN', 'GrN', 'gRn');
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the codes were the same currencies before, only
            // written so that some readers did not recognise them.
        }
    }
}
