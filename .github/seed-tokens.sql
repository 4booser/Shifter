-- The second database with rows in it: two sessions of one person, one of
-- them revoked, and one of somebody else. The token database has had indexes
-- added to it over rows nothing here had ever written.
INSERT INTO "Tokens" ("UserId", "Token", "ExpiresAt", "CreatedAt", "RevokedAt", "UserAgent")
VALUES
  (1, 'seeded-hash-one', TIMESTAMPTZ '2026-02-01 10:00:00+00', TIMESTAMPTZ '2026-01-01 10:00:00+00', NULL, 'Mozilla/5.0 (seed)'),
  (1, 'seeded-hash-two', TIMESTAMPTZ '2026-02-01 10:00:00+00', TIMESTAMPTZ '2026-01-02 10:00:00+00', TIMESTAMPTZ '2026-01-03 10:00:00+00', NULL),
  (2, 'seeded-hash-three', TIMESTAMPTZ '2026-02-01 10:00:00+00', TIMESTAMPTZ '2026-01-01 10:00:00+00', NULL, NULL);
