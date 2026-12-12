namespace Shifter.Infrastructure.Persistence;

/// <summary>Moves photos out of the listing's own row, where they used to live as a JSON array of data URLs, into
/// GigPhotos, one row and one address each.</summary>
/// <remarks>
/// Run by the migration that made GigPhotos, and once more by the release that reads it, as it starts: the
/// release before it keeps serving while the migration runs, and a listing it posts in that minute writes its
/// photos only to the old column. Both runs take only listings that have no photo rows yet, so the second one
/// finds nothing to do unless something was posted in between.
///
/// The old column stays as it was. The release before this one still reads it during a deploy, and a rollback
/// writes every listing's photos back into it (<see cref="CopyBackSql"/>) before the table goes, so that release
/// shows them all again. Dropping it is a later release's job, and this goes with it.
///
/// The listings are picked by <c>octet_length</c>, which Postgres knows without reading the column, where
/// <c>length</c> would read megabytes of every listing's old photos at every start.
///
/// A photo that is not a JPEG data URL or does not decode is left behind rather than stopping the deploy:
/// the server used to take any base64 after the prefix, so there may be rows that never were a picture. A lock
/// not had in time, or a statement cancelled, is not such a photo: that stops the run, which then counts as not
/// done rather than done without them.
/// </remarks>
public static class LegacyGigPhotos
{
    public const string CopySql = """
        DO $$
        DECLARE
            listing RECORD;
            photo RECORD;
        BEGIN
            FOR listing IN
                SELECT l."Id", l."PhotosJson", l."CreatedAt"
                FROM "GigListings" l
                WHERE octet_length(l."PhotosJson") > 4
                  AND NOT EXISTS (SELECT 1 FROM "GigPhotos" p WHERE p."ListingId" = l."Id")
            LOOP
                BEGIN
                    FOR photo IN
                        SELECT entry.value, entry.ordinality - 1 AS position
                        FROM jsonb_array_elements_text(listing."PhotosJson"::jsonb) WITH ORDINALITY AS entry(value, ordinality)
                    LOOP
                        BEGIN
                            IF photo.value LIKE 'data:image/jpeg;base64,%' THEN
                                INSERT INTO "GigPhotos" ("ListingId", "Key", "Position", "Data", "CreatedAt")
                                VALUES (
                                    listing."Id",
                                    replace(gen_random_uuid()::text, '-', ''),
                                    photo.position,
                                    decode(substr(photo.value, 24), 'base64'),
                                    listing."CreatedAt");
                            END IF;
                        EXCEPTION
                            WHEN lock_not_available OR query_canceled THEN RAISE;
                            WHEN others THEN NULL;
                        END;
                    END LOOP;
                EXCEPTION
                    WHEN lock_not_available OR query_canceled THEN RAISE;
                    WHEN others THEN NULL;
                END;
            END LOOP;
        END $$;
        """;

    /// <summary>Each listing's photos written back into its own row as the JSON array of data URLs it used to
    /// hold, for the release a rollback returns to. Postgres breaks base64 into lines; a data URL has none.</summary>
    public const string CopyBackSql = """
        UPDATE "GigListings" l
        SET "PhotosJson" = kept.photos
        FROM (
            SELECT p."ListingId",
                   json_agg('data:image/jpeg;base64,' || translate(encode(p."Data", 'base64'), E'\n', '')
                            ORDER BY p."Position", p."Id")::text AS photos
            FROM "GigPhotos" p
            GROUP BY p."ListingId"
        ) kept
        WHERE l."Id" = kept."ListingId";
        """;
}
