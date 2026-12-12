-- What has to hold of the seeded rows once every migration has run. Each
-- check names the promise it keeps; a migration that breaks one fails here,
-- on rows, rather than on production.
DO $$
BEGIN
  -- No row reads as version zero, so a day left at zero is a day a screen
  -- holding the date as empty saves over without a word.
  IF EXISTS (SELECT 1 FROM "Days" WHERE "Version" = 0) THEN
    RAISE EXCEPTION 'a day is still at version zero';
  END IF;

  IF NOT EXISTS (
    SELECT 1 FROM "Days" d JOIN "Users" u ON u."Id" = d."UserId"
    WHERE u."Login" = 'seed-two' AND d."Date" = DATE '2026-01-07' AND d."Version" = 3) THEN
    RAISE EXCEPTION 'a day past version zero was moved';
  END IF;

  -- Every column that names a person names one who is there.
  IF EXISTS (SELECT 1 FROM "Teams" t WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = t."OwnerUserId")) THEN
    RAISE EXCEPTION 'a team is owned by nobody';
  END IF;

  IF EXISTS (SELECT 1 FROM "TelegramLinks" l WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = l."UserId")) THEN
    RAISE EXCEPTION 'a chat is bound to nobody';
  END IF;

  IF EXISTS (
    SELECT 1 FROM "GigReviews" r
    WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = r."AuthorUserId")
       OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = r."TargetUserId")) THEN
    RAISE EXCEPTION 'a review names nobody';
  END IF;

  IF EXISTS (
    SELECT 1 FROM "ShiftSwaps" s
    WHERE NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = s."ProposerUserId")
       OR NOT EXISTS (SELECT 1 FROM "Users" u WHERE u."Id" = s."TargetUserId")) THEN
    RAISE EXCEPTION 'a swap names nobody';
  END IF;

  -- A team that lost its owner went to the person still in it, who runs it
  -- now; one with nobody left in it went. Seeded only where the keys were not
  -- there yet, so checked only where it was seeded.
  IF EXISTS (SELECT 1 FROM "Teams" WHERE "InviteCode" = 'SEED03') THEN
    RAISE EXCEPTION 'a team with nobody in it outlived its owner';
  END IF;

  IF EXISTS (SELECT 1 FROM "Teams" WHERE "InviteCode" = 'SEED02') AND NOT EXISTS (
    SELECT 1 FROM "Teams" t
    JOIN "Users" u ON u."Id" = t."OwnerUserId" AND u."Login" = 'seed-two'
    JOIN "TeamMembers" m ON m."TeamId" = t."Id" AND m."UserId" = u."Id" AND m."IsManager"
    WHERE t."InviteCode" = 'SEED02') THEN
    RAISE EXCEPTION 'a team whose owner was gone did not go to the person in it';
  END IF;

  -- The first listing's two pictures are rows of their own, in their order
  -- and byte for byte; the entry that never was a picture stayed behind.
  IF (
    SELECT array_agg(encode(p."Data", 'base64') ORDER BY p."Position")
    FROM "GigPhotos" p JOIN "GigListings" g ON g."Id" = p."ListingId"
    WHERE g."ShareSlug" = 'seedgig00001'
  ) IS DISTINCT FROM ARRAY['/9j/4AAQSkZJRg==', '/9j/2wBDAAg=']::text[] THEN
    RAISE EXCEPTION 'a listing''s photos did not come over as they were';
  END IF;
END
$$;
