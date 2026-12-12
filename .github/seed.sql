-- A database with rows in it.
--
-- Migrations have only ever been applied to an empty one, which hides every
-- failure that actually matters: a foreign key added over rows that already
-- exist, a unique index over duplicates, a NOT NULL on a populated table.
-- Production was the first non-empty database any migration had ever met.
--
-- Enough rows to exercise the shapes that go wrong, and nothing more. Columns
-- are named explicitly so a new column with a default does not break this
-- file — but a column that is NOT NULL and has no default has to be named
-- here too, and three of them were not. The job has therefore been failing on
-- its very first statement, which means the check it exists to perform has
-- never once run. CreatedAt, Archived, Status, Slots, PayAmount, JoinedAt.

INSERT INTO "Users" ("Login", "PasswordHash", "FirstName", "LastName", "CreatedAt")
VALUES
  ('seed-one', 'x', 'Seed', 'One', TIMESTAMPTZ '2026-01-01 10:00:00+00'),
  ('seed-two', 'x', 'Seed', 'Two', TIMESTAMPTZ '2026-01-01 10:00:00+00');

INSERT INTO "Locations" ("UserId", "Name", "Colour")
SELECT "Id", 'Seeded bar', '#4488CC' FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "Shifts" ("UserId", "Name", "StartTime", "EndTime", "SalaryPeriod", "SalaryAmount", "Archived")
SELECT "Id", 'Seeded shift', '18:00', '02:00', 0, 100, false FROM "Users" WHERE "Login" = 'seed-one';

-- The version a day is written at: zero, the way the released code wrote
-- them, while the migration that moves such days to one is still to run;
-- one once the released schema has it, since nothing would move them then.
SELECT CASE WHEN EXISTS (
         SELECT 1 FROM "__EFMigrationsHistory"
         WHERE "MigrationId" = '20261205125031_DaysStartAtOneAndOpenShiftsHaveAnIndex') THEN 1 ELSE 0 END
       AS day_version
\gset

INSERT INTO "Days" ("UserId", "Date", "Version")
SELECT "Id", DATE '2026-01-05', :day_version FROM "Users" WHERE "Login" = 'seed-one';

-- Tied to the seeded rows by name, not «any day crossed with any shift,
-- take the first». On an empty database those are the same thing; on one
-- with rows already in it — which is the entire point of this file — the
-- cross join picked somebody else's pair and collided with a unique index.
INSERT INTO "DayShifts" ("DayId", "ShiftId", "SalaryPeriod", "SalaryAmount", "StartTime", "EndTime", "BreakMinutes", "Worked")
SELECT d."Id", s."Id", 0, 100, '18:00', '02:00', 0, true
FROM "Days" d
JOIN "Users" u ON u."Id" = d."UserId" AND u."Login" = 'seed-one'
JOIN "Shifts" s ON s."UserId" = u."Id" AND s."Name" = 'Seeded shift'
WHERE d."Date" = DATE '2026-01-05';

-- A brief a day, as the released key allows: one per person per day, so a
-- key over more columns is built over rows rather than an empty table.
INSERT INTO "DailyBriefs" ("UserId", "Date", "Headline", "Body", "Source", "Language", "EarnedAtWriting", "ProjectedAtWriting", "CreatedAt")
SELECT "Id", DATE '2026-01-05', 'Seeded', 'Seeded brief', 'local', 'ru', 100, 100, TIMESTAMPTZ '2026-01-05 10:00:00+00'
FROM "Users" WHERE "Login" IN ('seed-one', 'seed-two');

INSERT INTO "DailyBriefs" ("UserId", "Date", "Headline", "Body", "Source", "Language", "EarnedAtWriting", "ProjectedAtWriting", "CreatedAt")
SELECT "Id", DATE '2026-01-06', 'Seeded', 'Seeded brief', 'local', 'uk', 100, 100, TIMESTAMPTZ '2026-01-06 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-one';

-- A team with both people in it, so ownership and membership are exercised.
INSERT INTO "Teams" ("Name", "OwnerUserId", "InviteCode", "CreatedAt")
SELECT 'Seeded crew', "Id", 'SEED01', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "TeamMembers" ("TeamId", "UserId", "DisplayName", "Colour", "JoinedAt")
SELECT t."Id", u."Id", u."FirstName", '#4488CC', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" u
WHERE t."InviteCode" = 'SEED01';

-- Two listings, because a unique index added to a new column has to survive
-- more than one row. Each names its own slug: since GigShareSlug shipped, the
-- seed goes in after it, and the column's default is the empty string, which
-- two rows cannot share. Twelve characters, like GigListing.NewSlug.
INSERT INTO "GigListings" ("OwnerUserId", "Venue", "Title", "City", "Category", "Date", "StartTime", "EndTime", "PayPeriod", "PayAmount", "Slots", "Status", "CreatedAt", "ShareSlug")
SELECT "Id", 'Seeded venue', 'Seeded gig', 'Kyiv', 0, DATE '2026-02-01', '18:00', '02:00', 'hour', 900, 1, 0, TIMESTAMPTZ '2026-01-01 10:00:00+00', 'seedgig00001'
FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "GigListings" ("OwnerUserId", "Venue", "Title", "City", "Category", "Date", "StartTime", "EndTime", "PayPeriod", "PayAmount", "Slots", "Status", "CreatedAt", "ShareSlug")
SELECT "Id", 'Seeded venue two', 'Seeded gig two', 'Kyiv', 0, DATE '2026-02-02', '18:00', '02:00', 'hour', 1100, 2, 0, TIMESTAMPTZ '2026-01-01 10:00:00+00', 'seedgig00002'
FROM "Users" WHERE "Login" = 'seed-two';

-- The first listing's photos, as the release that posted it kept them: inside
-- its row, three data URLs, one of which never was a picture. Where photos are
-- rows of their own already (a release from after GigPhotos), the release that
-- posted it put them there instead, as it would have.
UPDATE "GigListings"
SET "PhotosJson" = '["data:image/jpeg;base64,/9j/4AAQSkZJRg==","data:image/jpeg;base64,/9j/2wBDAAg=","data:image/png;base64,iVBORw0KGgo="]'
WHERE "ShareSlug" = 'seedgig00001';

DO $$
BEGIN
  IF to_regclass('"GigPhotos"') IS NOT NULL THEN
    INSERT INTO "GigPhotos" ("ListingId", "Key", "Position", "Data", "CreatedAt")
    SELECT g."Id", photo.key, photo.position, decode(photo.data, 'base64'), g."CreatedAt"
    FROM "GigListings" g,
      (VALUES ('5eed0000000000000000000000000001', 0, '/9j/4AAQSkZJRg=='),
              ('5eed0000000000000000000000000002', 1, '/9j/2wBDAAg=')) AS photo(key, position, data)
    WHERE g."ShareSlug" = 'seedgig00001';
  END IF;
END
$$;

-- Two rosters written before positions were rows. On the first, one job in
-- three spellings, another job, and somebody with none; on the second, the
-- same word as on the first, which has to stay a position of its own.
INSERT INTO "Rosters" ("UserId", "Title", "CreatedAtUtc", "UpdatedAtUtc")
SELECT "Id", 'Seeded roster', TIMESTAMPTZ '2026-01-01 10:00:00+00', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "Rosters" ("UserId", "Title", "CreatedAtUtc", "UpdatedAtUtc")
SELECT "Id", 'Seeded roster two', TIMESTAMPTZ '2026-01-01 10:00:00+00', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-two';

-- One row at a time, so the ids come out in this order and "the first
-- spelling" means the one written first.
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Толик', 'Кальяны', '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster';
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Гриша', 'кальяны ', '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster';
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Паша', 'КАЛЬЯНЫ', '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster';
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Света', 'Бар', '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster';
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Женя', NULL, '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster';
INSERT INTO "RosterPeople" ("RosterId", "Name", "Position", "Colour")
SELECT "Id", 'Оля', 'Бар', '#4488cc' FROM "Rosters" WHERE "Title" = 'Seeded roster two';

-- Shifts with hours, which have to come through with their hours.
INSERT INTO "RosterShifts" ("RosterId", "RosterPersonId", "Date", "StartTime", "EndTime")
SELECT p."RosterId", p."Id", DATE '2026-11-02', '12:00', '00:00'
FROM "RosterPeople" p JOIN "Rosters" r ON r."Id" = p."RosterId"
WHERE r."Title" = 'Seeded roster' AND p."Name" IN ('Толик', 'Женя');

-- ==== Everything else a person keeps ====
--
-- One row or two in each table a migration has touched or is likely to:
-- money, the catalogue, goals, the team's board, notifications. A key or an
-- index added over a table nobody seeded passes here and meets its first
-- row on production, which is the failure this file exists to move forward.

-- The same login in other letters. Nothing compares logins without case
-- today; an index that starts to has to say what happens to this pair.
INSERT INTO "Users" ("Login", "PasswordHash", "FirstName", "LastName", "CreatedAt")
VALUES ('Seed-One', 'x', 'Seed', 'Upper', TIMESTAMPTZ '2026-01-01 10:00:00+00');

-- A day at the version above (zero before the migration that moves such
-- days to one, the way days coloured or imported before every new day started
-- at one were left), and one well past it.
INSERT INTO "Days" ("UserId", "Date", "Version", "Tips", "Note")
SELECT "Id", DATE '2026-01-06', :day_version, 250, 'coloured, never saved' FROM "Users" WHERE "Login" = 'seed-two';

INSERT INTO "Days" ("UserId", "Date", "Version", "Colour")
SELECT "Id", DATE '2026-01-07', 3, '#AA3344' FROM "Users" WHERE "Login" = 'seed-two';

INSERT INTO "Break" ("ShiftId", "Duration")
SELECT "Id", INTERVAL '30 minutes' FROM "Shifts" WHERE "Name" = 'Seeded shift';

-- A position, sold on the seeded day at the price it had then.
INSERT INTO "Sales" ("UserId", "Name", "Price")
SELECT "Id", 'Seeded wine', 300 FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "DaySales" ("DayId", "SalesId", "Quantity", "UnitPrice", "Percentage")
SELECT d."Id", s."Id", 2, 300, 10
FROM "Days" d
JOIN "Users" u ON u."Id" = d."UserId" AND u."Login" = 'seed-one'
JOIN "Sales" s ON s."UserId" = u."Id" AND s."Name" = 'Seeded wine'
WHERE d."Date" = DATE '2026-01-05';

INSERT INTO "Payouts" ("UserId", "LocationId", "PeriodFrom", "PeriodTo", "Amount", "ReceivedOn")
SELECT u."Id", l."Id", DATE '2026-01-01', DATE '2026-01-31', 12000, DATE '2026-02-10'
FROM "Users" u JOIN "Locations" l ON l."UserId" = u."Id"
WHERE u."Login" = 'seed-one';

-- And one with no place, which a key on the place has to leave alone.
INSERT INTO "Payouts" ("UserId", "PeriodFrom", "PeriodTo", "Amount", "ReceivedOn")
SELECT "Id", DATE '2026-01-01', DATE '2026-01-15', 500, DATE '2026-01-20' FROM "Users" WHERE "Login" = 'seed-two';

INSERT INTO "PeriodSettlements" ("UserId", "LocationId", "PeriodFrom", "Stream", "Kind", "CreatedAt")
SELECT u."Id", l."Id", DATE '2025-12-01', 'all', 'written-off', TIMESTAMPTZ '2026-01-02 10:00:00+00'
FROM "Users" u JOIN "Locations" l ON l."UserId" = u."Id"
WHERE u."Login" = 'seed-one';

INSERT INTO "ExpenseRules" ("UserId", "Amount", "Kind", "Note", "Period", "DayOfMonth", "Weekday", "StartsOn", "SkippedDays", "CreatedAt")
SELECT "Id", 800, 'transport', 'Seeded pass', 'month', 1, 0, DATE '2026-01-01', '', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "Expenses" ("UserId", "Date", "Amount", "Kind")
SELECT "Id", DATE '2026-01-05', 120, 'other' FROM "Users" WHERE "Login" = 'seed-one';

-- A goal for the month with no anchor and one with, the two shapes the
-- partial unique indexes split them into.
INSERT INTO "Goals" ("UserId", "Period", "Amount")
SELECT "Id", 2, 30000 FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "Goals" ("UserId", "Period", "Amount", "Anchor")
SELECT "Id", 2, 45000, DATE '2026-01-01' FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "GoalCheers" ("UserId", "Period", "PeriodFrom", "Amount", "CelebratedAt")
SELECT "Id", 2, DATE '2026-01-01', 30000, TIMESTAMPTZ '2026-01-20 10:00:00+00' FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "EventTemplates" ("UserId", "Name", "Colour", "Kind", "Archived", "CreatedAt")
SELECT "Id", 'Seeded leave', '#33AA66', 0, false, TIMESTAMPTZ '2026-01-01 10:00:00+00' FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "Events" ("UserId", "Name", "Colour", "StartDate", "EndDate")
SELECT "Id", 'Seeded trip', '#33AA66', DATE '2026-03-01', DATE '2026-03-05' FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "DayAudits" ("UserId", "Date", "At", "Source", "ShiftCount", "WorkedCount", "Hours", "Earned", "Tips", "SalesUnits")
SELECT "Id", DATE '2026-01-05', TIMESTAMPTZ '2026-01-05 23:00:00+00', 'app', 1, 1, 8, 800, 0, 2 FROM "Users" WHERE "Login" = 'seed-one';

-- Notifications: a browser and a phone.
INSERT INTO "PushSubscriptions" ("UserId", "Endpoint", "P256dh", "Auth", "TimeZone", "Language", "NotifyTomorrow", "NotifyUnclosed", "NotifyAt", "CreatedAt")
SELECT "Id", 'https://fcm.googleapis.com/fcm/send/seeded', 'key', 'auth', 'Europe/Kyiv', 'ru', true, true, '19:00', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-one';

INSERT INTO "DeviceTokens" ("UserId", "Token", "Platform", "Language", "CreatedAt", "LastSeenAt")
SELECT "Id", 'ExponentPushToken[seeded]', 'ios', 'uk', TIMESTAMPTZ '2026-01-01 10:00:00+00', TIMESTAMPTZ '2026-01-02 10:00:00+00'
FROM "Users" WHERE "Login" = 'seed-two';

INSERT INTO "TelegramLinks" ("UserId", "ChatId", "TimeZone", "Language", "LinkedAt")
SELECT "Id", 7400000001, 'Europe/Kyiv', 'ru', TIMESTAMPTZ '2026-01-01 10:00:00+00' FROM "Users" WHERE "Login" = 'seed-one';

-- The crew's board: a day somebody cannot work, time off, a planned shift,
-- an offer to cover, a swap, somebody at the door and somebody who left.
INSERT INTO "Availabilities" ("TeamId", "UserId", "Date", "CreatedAt")
SELECT t."Id", u."Id", DATE '2026-02-03', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'seed-two';

INSERT INTO "LeaveRequests" ("TeamId", "UserId", "From", "To", "Status", "CreatedAt")
SELECT t."Id", u."Id", DATE '2026-02-10', DATE '2026-02-12', 0, TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'seed-two';

INSERT INTO "PlannedAssignments" ("TeamId", "UserId", "Date", "Title", "StartTime", "EndTime", "Status", "CreatedAt")
SELECT t."Id", u."Id", DATE '2026-02-04', 'Seeded evening', '18:00', '02:00', 1, TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'seed-two';

INSERT INTO "CoverOffers" ("TeamId", "OwnerUserId", "ClaimantUserId", "Date", "ShiftName", "StartTime", "EndTime", "CreatedAt")
SELECT t."Id", o."Id", c."Id", DATE '2026-02-05', 'Seeded shift', '18:00', '02:00', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" o, "Users" c
WHERE t."InviteCode" = 'SEED01' AND o."Login" = 'seed-one' AND c."Login" = 'seed-two';

INSERT INTO "ShiftSwaps" ("TeamId", "ProposerUserId", "TargetUserId", "ProposerDate", "ProposerShiftName", "ProposerStart", "ProposerEnd", "TargetDate", "TargetShiftName", "TargetStart", "TargetEnd", "Status", "CreatedAt")
SELECT t."Id", p."Id", q."Id", DATE '2026-02-06', 'Seeded shift', '18:00', '02:00', DATE '2026-02-07', 'Seeded shift', '18:00', '02:00', 0, TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" p, "Users" q
WHERE t."InviteCode" = 'SEED01' AND p."Login" = 'seed-one' AND q."Login" = 'seed-two';

INSERT INTO "TeamJoinRequests" ("TeamId", "UserId", "DisplayName", "RequestedAt")
SELECT t."Id", u."Id", 'Upper', TIMESTAMPTZ '2026-01-01 10:00:00+00'
FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'Seed-One';

INSERT INTO "TeamFormerMembers" ("TeamId", "UserId", "DisplayName", "LeftAt")
SELECT t."Id", u."Id", 'Upper', TIMESTAMPTZ '2025-12-01 10:00:00+00'
FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'Seed-One';

-- A reply to a gig, quiet, with no contacts in it, and a review either way.
INSERT INTO "GigResponses" ("ListingId", "UserId", "CreatedAt")
SELECT g."Id", u."Id", TIMESTAMPTZ '2026-01-02 10:00:00+00'
FROM "GigListings" g, "Users" u WHERE g."ShareSlug" = 'seedgig00001' AND u."Login" = 'seed-two';

INSERT INTO "GigReviews" ("ListingId", "AuthorUserId", "TargetUserId", "ByEmployer", "Rating", "CreatedAt")
SELECT g."Id", a."Id", b."Id", true, 5, TIMESTAMPTZ '2026-02-02 10:00:00+00'
FROM "GigListings" g, "Users" a, "Users" b
WHERE g."ShareSlug" = 'seedgig00001' AND a."Login" = 'seed-one' AND b."Login" = 'seed-two';

-- ==== Rows that name nobody ====
--
-- What an account removed straight from the users table left behind before
-- these columns had keys: a team whose owner is gone, with somebody still in
-- it and with nobody, and a chat, a review and a swap naming an account that
-- no longer exists. Only where the keys are not there yet; once they are, a
-- chat naming nobody cannot be written, which is the point of them.
DO $$
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM pg_constraint
    WHERE conname = 'FK_TelegramLinks_Users_UserId' AND connamespace = current_schema()::regnamespace
  ) THEN
    INSERT INTO "Teams" ("Name", "OwnerUserId", "InviteCode", "CreatedAt")
    VALUES ('Seeded crew, owner gone', 2147480001, 'SEED02', TIMESTAMPTZ '2026-01-01 10:00:00+00'),
           ('Seeded crew, nobody left', 2147480001, 'SEED03', TIMESTAMPTZ '2026-01-01 10:00:00+00');

    INSERT INTO "TeamMembers" ("TeamId", "UserId", "DisplayName", "Colour", "JoinedAt")
    SELECT t."Id", u."Id", u."FirstName", '#4488CC', TIMESTAMPTZ '2026-01-01 10:00:00+00'
    FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED02' AND u."Login" = 'seed-two';

    INSERT INTO "TelegramLinks" ("UserId", "ChatId", "TimeZone", "Language", "LinkedAt")
    VALUES (2147480001, 7400000002, 'Europe/Kyiv', 'ru', TIMESTAMPTZ '2026-01-01 10:00:00+00');

    INSERT INTO "GigReviews" ("ListingId", "AuthorUserId", "TargetUserId", "ByEmployer", "Rating", "CreatedAt")
    SELECT g."Id", 2147480001, u."Id", false, 2, TIMESTAMPTZ '2026-02-02 10:00:00+00'
    FROM "GigListings" g, "Users" u WHERE g."ShareSlug" = 'seedgig00002' AND u."Login" = 'seed-two';

    INSERT INTO "ShiftSwaps" ("TeamId", "ProposerUserId", "TargetUserId", "ProposerDate", "ProposerShiftName", "ProposerStart", "ProposerEnd", "TargetDate", "TargetShiftName", "TargetStart", "TargetEnd", "Status", "CreatedAt")
    SELECT t."Id", 2147480001, u."Id", DATE '2026-02-06', 'Seeded shift', '18:00', '02:00', DATE '2026-02-07', 'Seeded shift', '18:00', '02:00', 0, TIMESTAMPTZ '2026-01-01 10:00:00+00'
    FROM "Teams" t, "Users" u WHERE t."InviteCode" = 'SEED01' AND u."Login" = 'seed-two';
  END IF;
END
$$;

-- Sessions: two of one person, one of them spent, and one of somebody else.
-- They used to be seeded into a database of their own; since they moved into
-- this one they are seeded here, once the released schema has the table. The
-- release that moved them made the table empty, so before it there is
-- nothing to seed.
DO $$
BEGIN
  IF to_regclass('"Tokens"') IS NOT NULL THEN
    INSERT INTO "Tokens" ("UserId", "Token", "ExpiresAt", "CreatedAt", "RevokedAt", "UserAgent")
    SELECT u."Id", s.token, TIMESTAMPTZ '2026-02-01 10:00:00+00', s.created, s.revoked, s.agent
    FROM "Users" u
    JOIN (VALUES
      ('seed-one', 'seeded-hash-one', TIMESTAMPTZ '2026-01-01 10:00:00+00', NULL::timestamptz, 'Mozilla/5.0 (seed)'),
      ('seed-one', 'seeded-hash-two', TIMESTAMPTZ '2026-01-02 10:00:00+00', TIMESTAMPTZ '2026-01-03 10:00:00+00', NULL),
      ('seed-two', 'seeded-hash-three', TIMESTAMPTZ '2026-01-01 10:00:00+00', NULL, NULL)
    ) AS s(login, token, created, revoked, agent) ON s.login = u."Login";
  END IF;
END
$$;
