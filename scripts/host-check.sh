#!/bin/bash
# Runs what cron runs on the server — the nightly dump, the restore drill, the
# offsite copy, the watch — against a real Postgres from the production compose
# file, and breaks things under them on purpose.
#
#   bash scripts/host-check.sh
#
# These scripts run at night on one machine and nobody sees them run. Every
# way they have been wrong was found by reading them, months late: an offsite
# hook that had never once been called, a drill that passed a dump with no
# indexes in it and failed an honest one because somebody had deleted their
# account. Each of those is a case here, and CI runs them on every proposal
# (ci.yml, "The backup, restored").
#
# Needs docker with compose, openssl and python3, which is what a runner has.
# RESTIC_BIN names a restic to use where there is no pinned build to fetch,
# which is everywhere but Linux; HOST_CHECK_PORTS names two free ports instead
# of letting the system choose them.
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)

# Its own directory name, because compose names a project after it: this must
# never be the stack somebody is developing against on the same machine.
STACK=$TMP/host-check
HOST=$TMP/host
GOOD=$TMP/good

LOG=
CODE=0
CASE=
PINGS_PID=
TLS_PID=

compose() { docker compose -f "$STACK/compose.prod.yaml" --env-file "$STACK/.env" "$@"; }

cleanup() {
  local code=$?

  trap - EXIT
  [ -z "$PINGS_PID" ] || kill "$PINGS_PID" 2>/dev/null || true
  [ -z "$TLS_PID" ] || kill "$TLS_PID" 2>/dev/null || true
  compose down -v >/dev/null 2>&1 || true
  rm -rf "$TMP"
  exit "$code"
}

trap cleanup EXIT

# ==== Saying what is being checked, and what was not so ====

step() {
  CASE=$*
  printf '\n== %s\n' "$CASE"
}

die() {
  printf '\nNOT SO: %s\n  while checking: %s\n' "$*" "$CASE" >&2

  if [ -n "$LOG" ] && [ -f "$LOG" ]; then
    echo "  --- $LOG" >&2
    sed 's/^/  | /' "$LOG" >&2
  fi

  if [ -f "$STACK/status/watch.report" ]; then
    echo "  --- the watch's report" >&2
    sed 's/^/  | /' "$STACK/status/watch.report" >&2
  fi

  exit 1
}

# as_cron <log> <command...> — the way cron runs it: an empty environment,
# both streams into the log. The log starts empty, so what is asserted about
# it afterwards is about this run.
as_cron() {
  LOG=$1
  shift
  CODE=0
  : > "$LOG"
  env -i PATH="$PATH" HOME="$HOME" STACK="$STACK" "$@" >> "$LOG" 2>&1 || CODE=$?
  sed 's/^/   /' "$LOG"
}

passed() { [ "$CODE" -eq 0 ] || die "it exited $CODE, and should have passed"; }
failed() { [ "$CODE" -ne 0 ] || die "it exited 0, and should have failed"; }
said() { grep -E -q -- "$1" "$LOG" || die "nothing in the log matches: $1"; }
not_said() { ! grep -E -q -- "$1" "$LOG" || die "the log has a line matching: $1"; }

backup() { as_cron "$STACK/backups/backup.log" "$STACK/docker/backup.sh"; }
drill() { as_cron "$STACK/backups/restore-drill.log" "$STACK/docker/restore-drill.sh" "$@"; }
watch() { as_cron "$STACK/backups/watch.log" "$STACK/docker/watch.sh"; }
verdict() { as_cron "$TMP/verdict.log" "$STACK/docker/watch.sh" verdict; }

reported() { grep -E -q -- "$1" "$STACK/status/watch.report" || die "nothing in the watch's report matches: $1"; }
not_reported() { ! grep -E -q -- "$1" "$STACK/status/watch.report" || die "the watch's report has a line matching: $1"; }
status_is() { grep -E -q -- "^[0-9]+ [^ ]+ $2( |\$)" "$STACK/status/$1" || die "status/$1 does not say $2: $(cat "$STACK/status/$1" 2>/dev/null)"; }

# ==== The database ====

# db <database> [psql arguments] — SQL on stdin.
db() {
  local name=$1

  shift
  compose exec -T db psql -U shifter_user -d "$name" -X -q -tA -v ON_ERROR_STOP=1 "$@"
}

ask() { db "$1" -c "$2" </dev/null; }

# Asked over TCP. While the image sets a new database up it runs a server
# that listens on the socket alone, and that one says it is ready a moment
# before it is stopped for good.
db_ready() {
  for _ in $(seq 1 90); do
    if compose exec -T db pg_isready -h 127.0.0.1 -U shifter_user -d shifter </dev/null >/dev/null 2>&1; then
      return 0
    fi
    sleep 1
  done

  die "the database did not come back"
}

no_scratch() {
  local left

  left=$(ask postgres "SELECT count(*) FROM pg_database WHERE datname LIKE 'restore_drill%'")
  [ "$left" = 0 ] || die "$left scratch database(s) left behind"
}

# ==== The dumps ====

night() { dirname "$(find "$STACK/backups" -mindepth 2 -maxdepth 2 -name shifter.sql.gz | sort | tail -n 1)"; }

# The pair as backup.sh made it, put back after each case that spoiled it.
good() { cp "$GOOD/shifter.sql.gz" "$GOOD/tokens.sql.gz" "$(night)/"; }

# spoil <database> — a dump made of the SQL on stdin, in place of the good one.
spoil() { gzip -c > "$(night)/$1.sql.gz"; }

# dump_of <database> — pg_dump's own, asked for the way backup.sh asks.
dump_of() { compose exec -T db pg_dump -U shifter_user --no-owner "$1" </dev/null; }

# aged <hours> <file...> — as if written that long ago.
aged() {
  local hours=$1

  shift
  python3 - "$hours" "$@" <<'PY'
import os, sys, time
then = time.time() - float(sys.argv[1]) * 3600
for path in sys.argv[2:]:
    os.utime(path, (then, then))
PY
}

# The date that many days ago, in UTC, which is what the watch counts in.
days_ago() {
  python3 -c 'import datetime, sys; print(datetime.datetime.now(datetime.timezone.utc).date() - datetime.timedelta(days=int(sys.argv[1])))' "$1"
}

# ==== The settings ====

# What every run of the watch here is told, so that the machine this happens
# to run on — how full its disk is, when it was last upgraded — is not part
# of the answer.
QUIET="WATCH_SERVICES='db'
WATCH_HOST_ROOT='$HOST'
WATCH_DISK_PCT=101"

settings() {
  { echo "$QUIET"; cat; } > "$STACK/.backup.env"
  chmod 600 "$STACK/.backup.env"
}

forget_watch() { rm -f "$STACK"/status/watch.told-* "$STACK"/status/watch.pinged-week "$STACK"/status/watch.events; }

PORTS=${HOST_CHECK_PORTS:-}

free_port() {
  if [ -n "$PORTS" ]; then
    echo "${PORTS%% *}"
  else
    python3 -c 'import socket; s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1])'
  fi
}

# ==== A stack that is only a database ====

step "the stack"

# The directory for the logs is made by docker/release.sh on a server.
mkdir -p "$STACK/backups" "$HOST" "$GOOD"
cp "$ROOT/compose.prod.yaml" "$STACK/"
cp -R "$ROOT/docker" "$STACK/docker"
chmod +x "$STACK"/docker/*.sh

cat > "$STACK/.env" <<'ENV'
POSTGRES_PASSWORD=host-check
SHIFTER_JWT_KEY=host-check-key-thirty-two-characters!!
SITE_ADDRESS=:80
ENV

compose up -d --wait db
db_ready

# The shapes a dump of the real schema has: quoted mixed-case names, identity
# columns, a unique index, foreign keys that cascade, a table with no rows in
# it yet, and the migration history EF keeps.
db shifter <<'SQL'
CREATE TABLE "__EFMigrationsHistory" (
  "MigrationId" varchar(150) NOT NULL,
  "ProductVersion" varchar(32) NOT NULL,
  CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);
INSERT INTO "__EFMigrationsHistory" VALUES
  ('20260101000000_Init', '10.0.0'),
  ('20261101000000_Goals', '10.0.0');

CREATE TABLE "Users" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "Login" text NOT NULL,
  CONSTRAINT "PK_Users" PRIMARY KEY ("Id")
);
CREATE UNIQUE INDEX "IX_Users_Login" ON "Users" ("Login");

CREATE TABLE "Locations" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "UserId" integer NOT NULL,
  "Name" text NOT NULL,
  CONSTRAINT "PK_Locations" PRIMARY KEY ("Id"),
  CONSTRAINT "FK_Locations_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_Locations_UserId" ON "Locations" ("UserId");

CREATE TABLE "Days" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "UserId" integer NOT NULL,
  "Date" date NOT NULL,
  CONSTRAINT "PK_Days" PRIMARY KEY ("Id"),
  CONSTRAINT "FK_Days_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_Days_UserId" ON "Days" ("UserId");

CREATE TABLE "DayShifts" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "DayId" integer NOT NULL,
  "Amount" numeric NOT NULL,
  CONSTRAINT "PK_DayShifts" PRIMARY KEY ("Id"),
  CONSTRAINT "FK_DayShifts_Days_DayId" FOREIGN KEY ("DayId") REFERENCES "Days" ("Id") ON DELETE CASCADE
);
CREATE INDEX "IX_DayShifts_DayId" ON "DayShifts" ("DayId");

CREATE TABLE "Goals" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "UserId" integer NOT NULL,
  "Title" text NOT NULL,
  CONSTRAINT "PK_Goals" PRIMARY KEY ("Id"),
  CONSTRAINT "FK_Goals_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Payouts" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "UserId" integer NOT NULL,
  "Amount" numeric NOT NULL,
  CONSTRAINT "PK_Payouts" PRIMARY KEY ("Id"),
  CONSTRAINT "FK_Payouts_Users_UserId" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

INSERT INTO "Users" ("Login") VALUES ('first'), ('second'), ('leaving');
INSERT INTO "Locations" ("UserId", "Name") VALUES (1, 'bar'), (1, 'cafe'), (3, 'kiosk');
INSERT INTO "Days" ("UserId", "Date") VALUES (1, '2026-01-05'), (1, '2026-01-06'), (2, '2026-01-05'), (3, '2026-01-05');
INSERT INTO "DayShifts" ("DayId", "Amount") VALUES (1, 100), (1, 50), (2, 70), (3, 80), (4, 90);
INSERT INTO "Goals" ("UserId", "Title") VALUES (1, 'a bicycle'), (3, 'a holiday');
SQL

db tokens <<'SQL'
CREATE TABLE "__EFMigrationsHistory" (
  "MigrationId" varchar(150) NOT NULL,
  "ProductVersion" varchar(32) NOT NULL,
  CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);
INSERT INTO "__EFMigrationsHistory" VALUES ('20260101000000_Init', '10.0.0');

CREATE TABLE "Tokens" (
  "Id" integer GENERATED BY DEFAULT AS IDENTITY,
  "UserId" integer NOT NULL,
  "Hash" text NOT NULL,
  "ExpiresAt" timestamp with time zone NOT NULL,
  CONSTRAINT "PK_Tokens" PRIMARY KEY ("Id")
);
CREATE INDEX "IX_Tokens_UserId" ON "Tokens" ("UserId");

INSERT INTO "Tokens" ("UserId", "Hash", "ExpiresAt") VALUES
  (1, 'aa', '2027-01-01 00:00:00+00'),
  (1, 'bb', '2026-01-01 00:00:00+00'),
  (2, 'cc', '2027-01-01 00:00:00+00'),
  (3, 'dd', '2026-01-01 00:00:00+00');
SQL

# ==== The nightly dump ====

step "a dump with nowhere to go says so, and is still a dump"

backup
passed
said 'offsite: not configured'
said 'backup ok: .* \(7 tables\)'
not_said 'offsite ok'
status_is backup ok
status_is offsite unset

[ -s "$(night)/shifter.sql.gz" ] && [ -s "$(night)/tokens.sql.gz" ] || die "the night has no pair of dumps in it"

cp "$(night)/shifter.sql.gz" "$(night)/tokens.sql.gz" "$GOOD/"
gzip -dc < "$GOOD/shifter.sql.gz" > "$GOOD/shifter.sql"
gzip -dc < "$GOOD/tokens.sql.gz" > "$GOOD/tokens.sql"

step "the offsite command in the stack's .env is not run, and the log says where it belongs"

echo "OFFSITE_CMD=touch $TMP/must-not-exist" >> "$STACK/.env"
backup
passed
said 'offsite: not configured'
said 'OFFSITE_CMD is set in \.env'
[ ! -e "$TMP/must-not-exist" ] || die "the command from .env was run"
sed -i.bak '/^OFFSITE_CMD=/d' "$STACK/.env" && rm -f "$STACK/.env.bak"

step "an offsite command in .backup.env is run by bash with the night as \$1"

settings <<EOF
OFFSITE_CMD='mkdir -p "$TMP/away" && cp -R "\$1" "$TMP/away/\$(basename "\$1")" | cat'
EOF
backup
passed
said 'offsite ok'
said 'backup ok'
status_is offsite ok
cmp -s "$(night)/shifter.sql.gz" "$TMP/away/$(basename "$(night)")/shifter.sql.gz" || die "the night's dump is not where the command was to put it"

step "an offsite command that fails fails the backup, and the dumps stay"

settings <<'EOF'
OFFSITE_CMD='echo no route to the bucket >&2; exit 7'
EOF
backup
failed
said 'offsite FAIL \(command, exit 7\)'
said 'backup FAIL'
not_said 'backup ok'
status_is backup FAIL
status_is offsite FAIL
gzip -t < "$(night)/shifter.sql.gz" || die "the night's dump did not survive the failed upload"

step "settings that are not shell cost the offsite copy and not the dump"

printf "%s\nOFFSITE_CMD='unfinished\n" "$QUIET" > "$STACK/.backup.env"
tonight=$(night)
mv "$tonight/shifter.sql.gz" "$TMP/earlier.sql.gz"
backup
failed
said 'offsite FAIL: .*\.backup\.env could not be read as shell'
not_said 'backup ok'
gzip -t < "$tonight/shifter.sql.gz" || die "there is no dump"

REAL_DOCKER=$(command -v docker)

# fake_docker <directory> <exit status> <command> — a docker whose pg_dump
# writes what that command writes and ends with that status; all else is
# docker.
fake_docker() {
  mkdir -p "$1"
  cat > "$1/docker" <<EOF
#!/bin/bash
case " \$* " in
  *' pg_dump '*)
    $3
    exit $2
    ;;
esac
exec "$REAL_DOCKER" "\$@"
EOF
  chmod +x "$1/docker"
}

fake_docker "$TMP/dies" 1 "head -n 40 '$GOOD/shifter.sql'"
fake_docker "$TMP/short" 0 "head -n 40 '$GOOD/shifter.sql'"
# Whole, finished, and not this database: the two tables of the other one.
fake_docker "$TMP/small" 0 "cat '$GOOD/tokens.sql'"

step "a pg_dump that dies half way leaves no file under the dump's name"

settings </dev/null
good
PATH="$TMP/dies:$PATH" backup
failed
said 'backup FAIL'
not_said 'backup ok'
[ -z "$(find "$(night)" -name '*.part')" ] || die "half a dump was left behind"
cmp -s "$(night)/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "the half-made dump replaced the earlier one"

step "a dump that ends early is not kept, whatever pg_dump's exit status says"

PATH="$TMP/short:$PATH" backup
failed
said "backup FAIL.*the shifter dump is cut short"
cmp -s "$(night)/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "the cut-short dump replaced the earlier one"

step "nor is a whole dump with next to no tables in it"

PATH="$TMP/small:$PATH" backup
failed
said 'backup FAIL.*only 2 tables in shifter dump'
not_said 'backup ok'
[ -z "$(find "$(night)" -name '*.part')" ] || die "the dump that was turned down was left behind"
cmp -s "$(night)/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "the dump that was turned down replaced the earlier one"

step "a second run that gets shifter and fails on tokens leaves the night's pair as it was"

# shifter comes out whole and different from the good one; tokens dies half way.
mkdir -p "$TMP/half"
cat > "$TMP/half/docker" <<EOF
#!/bin/bash
case " \$* " in
  *' pg_dump '*' tokens '*)
    head -n 5 '$GOOD/tokens.sql'
    exit 1
    ;;
  *' pg_dump '*)
    echo '-- a second run'
    cat '$GOOD/shifter.sql'
    exit 0
    ;;
esac
exec "$REAL_DOCKER" "\$@"
EOF
chmod +x "$TMP/half/docker"

good
PATH="$TMP/half:$PATH" backup
failed
said 'backup FAIL.*pg_dump of tokens did not finish'
[ -z "$(find "$(night)" -name '*.part')" ] || die "a dump that was never published was left behind"
cmp -s "$(night)/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "shifter was replaced although tokens was not: the pair is from two runs"
cmp -s "$(night)/tokens.sql.gz" "$GOOD/tokens.sql.gz" || die "tokens changed"

step "nights older than a fortnight go, and a drill's leftovers; whatever else is under backups/ stays"

mkdir -p "$STACK/backups/2020-01-01" "$STACK/backups/.drill.killed" "$STACK/backups/somebody-elses"
echo old > "$STACK/backups/2020-01-01/tokens.sql.gz"
echo theirs > "$STACK/backups/somebody-elses/copy.sql.gz"
aged 400 "$STACK/backups/2020-01-01" "$STACK/backups/.drill.killed" "$STACK/backups/somebody-elses"
backup
passed
[ ! -e "$STACK/backups/2020-01-01" ] || die "a night from long ago was kept"
[ ! -e "$STACK/backups/.drill.killed" ] || die "a drill's working directory from long ago was kept"
[ -s "$STACK/backups/somebody-elses/copy.sql.gz" ] || die "a directory that is not a night was removed"
rm -rf "${STACK:?}/backups/somebody-elses"

# ==== The restore drill ====

step "an honest pair of dumps passes, both databases, counted and compared"

backup
passed
drill
passed
said 'restoring the local dumps of '
said 'shifter: loaded in [0-9]+s'
said 'ok shifter: 7 tables, [0-9]+ indexes, [0-9]+ constraints, the same as live at 20261101000000_Goals'
said 'ok shifter\.Users: live 3, restored 3'
said 'ok shifter\.Payouts: live 0, restored 0'
said 'ok shifter: 7 tables counted, none lost its rows'
said 'tokens: loaded in [0-9]+s'
said 'ok tokens: 2 tables, [0-9]+ indexes, [0-9]+ constraints, the same as live at 20260101000000_Init'
said 'ok tokens\.Tokens: live 4, restored 4'
said 'PASS restore drill \(local dumps of '
status_is restore-drill ok
no_scratch

step "rows deleted since the dump are not a failure"

db shifter <<'SQL'
DELETE FROM "Users" WHERE "Login" = 'leaving';
SQL
db tokens <<'SQL'
DELETE FROM "Tokens" WHERE "ExpiresAt" < now();
SQL
drill
passed
said 'ok shifter\.Users: live 2, restored 3'
said 'ok shifter\.Locations: live 2, restored 3'
said 'ok shifter\.DayShifts: live 4, restored 5'
said 'ok tokens\.Tokens: live 2, restored 4'
said 'PASS restore drill'

step "a table that got its first rows after the dump is not a lost table"

db shifter <<'SQL'
INSERT INTO "Payouts" ("UserId", "Amount") VALUES (1, 500);
SQL
drill
passed
said 'ok shifter\.Payouts: live 1, restored 0; the dump holds the table empty'

step "a dump cut off before its indexes and constraints fails as truncated"

awk '/^-- Name: .*; Type: (CONSTRAINT|INDEX|FK CONSTRAINT);/ { exit } { print }' "$GOOD/shifter.sql" > "$TMP/cut.sql"
grep -q '^COPY public."Users"' "$TMP/cut.sql" || die "the cut removed the rows as well"
! grep -q 'ADD CONSTRAINT "PK_Users"' "$TMP/cut.sql" || die "the cut left the constraints in"
spoil shifter < "$TMP/cut.sql"
drill
failed
said 'FAIL shifter: dump truncated'
not_said 'PASS'
status_is restore-drill FAIL
no_scratch

step "an archive cut in half fails"

head -c $(( $(wc -c < "$GOOD/shifter.sql.gz") / 2 )) "$GOOD/shifter.sql.gz" > "$(night)/shifter.sql.gz"
drill
failed
said 'FAIL shifter: the dump is not a readable gzip archive'
no_scratch

step "a file that is not gzip at all fails"

cp "$GOOD/shifter.sql" "$(night)/shifter.sql.gz"
drill
failed
said 'FAIL shifter: the dump is not a readable gzip archive'
no_scratch

step "a statement that fails on the way in fails the drill, in psql's words: an index made twice"

awk '{ print } /^CREATE INDEX "IX_Locations_UserId" / { print }' "$GOOD/shifter.sql" | spoil shifter
drill
failed
said 'ERROR: .*relation "IX_Locations_UserId" already exists'
said 'FAIL shifter: the dump would not load'
no_scratch

step "and a foreign key over a row that has no parent"

awk -F'\t' -v OFS='\t' '
  /^COPY public\."Locations" / { rows = 1; print; next }
  rows && /^\\\.$/             { rows = 0 }
  rows && !spoilt              { $2 = 999; spoilt = 1 }
  { print }' "$GOOD/shifter.sql" | spoil shifter
drill
failed
said 'ERROR: .*violates foreign key constraint "FK_Locations_Users_UserId"'
said 'FAIL shifter: the dump would not load'
no_scratch

step "a table whose rows are missing from the dump fails by name"

awk '
  /^COPY public\."Goals" / { skip = 1 }
  !skip                    { print }
  skip && /^\\\.$/         { skip = 0 }' "$GOOD/shifter.sql" | spoil shifter
drill
failed
said 'FAIL shifter\.Goals: live 1, restored 0, and the dump has no rows section for it'
said 'FAIL shifter: 1 of 7 tables came back without their rows'
no_scratch

step "an index missing from the dump fails by name"

grep -v '^CREATE INDEX "IX_Days_UserId" ' "$GOOD/shifter.sql" | spoil shifter
drill
failed
said 'FAIL shifter: in live, missing from the copy: index IX_Days_UserId'
said 'FAIL shifter: the restored copy is not the schema the live database has \(1 objects differ\)'
no_scratch

step "a dump of an empty database fails: it has no migration history in it"

ask postgres 'CREATE DATABASE host_check_bare'
dump_of host_check_bare | spoil shifter
drill
failed
said 'FAIL shifter: the dump has no migration history in it, and the live database is at 20261101000000_Goals'
not_said 'PASS'
no_scratch

step "and so does one with the whole schema and nobody's rows"

# What a database looks like that was migrated and never used: every table,
# every index, the history of its migrations, and nothing else.
db host_check_bare < "$GOOD/shifter.sql" > /dev/null
db host_check_bare <<'SQL'
TRUNCATE "Users", "Locations", "Days", "DayShifts", "Goals", "Payouts";
SQL
dump_of host_check_bare | spoil shifter
ask postgres 'DROP DATABASE host_check_bare'
drill
failed
said 'ok shifter: 7 tables, [0-9]+ indexes, [0-9]+ constraints, the same as live at 20261101000000_Goals'
said 'ok shifter\.Users: live [0-9]+, restored 0; the dump holds the table empty'
said 'FAIL shifter: the live database has rows in [0-9]+ table\(s\) and the restored copy has none in any'
not_said 'PASS'
no_scratch

step "a table the live database has and the dump does not fails by name"

good
db shifter <<'SQL'
CREATE TABLE "Extras" ("Id" integer NOT NULL, CONSTRAINT "PK_Extras" PRIMARY KEY ("Id"));
SQL
drill
failed
said 'FAIL shifter: in live, missing from the copy: table Extras'
no_scratch
db shifter <<'SQL'
DROP TABLE "Extras";
SQL

step "a release that changed the schema since the dump is not a failure"

db shifter <<'SQL'
INSERT INTO "__EFMigrationsHistory" VALUES ('20261201000000_Later', '10.0.0');
CREATE TABLE "Later" ("Id" integer NOT NULL, CONSTRAINT "PK_Later" PRIMARY KEY ("Id"));
SQL
drill
passed
said 'shifter: live is at 20261201000000_Later and the dump at 20261101000000_Goals'
said 'ok shifter\.Later: live 0; the table is newer than the dump'
said 'PASS restore drill'
db shifter <<'SQL'
DROP TABLE "Later";
DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261201000000_Later';
SQL

step "the second database is drilled as well"

awk '/^-- Name: .*; Type: (CONSTRAINT|INDEX|FK CONSTRAINT);/ { exit } { print }' "$GOOD/tokens.sql" | spoil tokens
drill
failed
said 'ok shifter: 7 tables counted'
said 'FAIL tokens: dump truncated'
no_scratch

rm -f "$(night)/tokens.sql.gz"
drill
failed
said 'FAIL tokens: there is no tokens\.sql\.gz'
no_scratch

step "dumps three days old fail the drill"

good
aged 73 "$(night)/shifter.sql.gz" "$(night)/tokens.sql.gz"
drill
failed
said 'FAIL the newest of the local dumps is 3 days old'
good

# ==== The copy that is not on this machine ====

step "the offsite drill has nothing to do while nothing is configured"

drill --offsite
passed
said 'offsite drill skipped'
status_is restore-drill-offsite unset

step "the night's dumps go into a restic repository, which the first night makes"

RESTIC_LINE=

if [ -n "${RESTIC_BIN:-}" ]; then
  RESTIC_LINE="RESTIC_BIN='$RESTIC_BIN'"
fi

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='host-check'
$RESTIC_LINE
EOF
backup
passed
said 'no repository there yet; creating it'
said 'snapshot [0-9a-f]+ saved'
said 'offsite ok'
said 'backup ok'
status_is offsite ok
[ -f "$TMP/bucket/config" ] || die "there is no repository where the settings say"

if [ -z "${RESTIC_BIN:-}" ]; then
  pinned=$(sed -n 's/^RESTIC_VERSION=//p' "$ROOT/docker/offsite.sh")
  [ -n "$pinned" ] && [ -x "$STACK/bin/restic-$pinned" ] || die "the pinned restic was not fetched into the stack"
fi

step "and the second night goes into the same one"

backup
passed
not_said 'creating it'
said 'offsite ok'

step "the offsite drill restores what left the machine"

drill --offsite
passed
said 'restoring the offsite dumps of '
said 'ok shifter: 7 tables counted'
said 'PASS restore drill \(offsite dumps of '
status_is restore-drill-offsite ok
no_scratch
[ -z "$(find "$STACK/backups" -name '.drill.*')" ] || die "the drill left its working directory behind"

step "an offsite copy three days old fails the offsite drill"

aged 73 "$(night)/shifter.sql.gz" "$(night)/tokens.sql.gz"
as_cron "$TMP/push.log" bash "$STACK/docker/offsite.sh" push "$(night)"
passed
good
drill --offsite
failed
said 'FAIL the newest of the offsite dumps is 3 days old'
backup
passed

step "the nights in the offsite copy can be listed, and any one of them brought back"

# The one sent three days old, which is no longer the newest.
older=$(sed -n 's/.*snapshot \([0-9a-f]*\) saved.*/\1/p' "$TMP/push.log")
[ -n "$older" ] || die "the push did not say which snapshot it made"
as_cron "$TMP/list.log" bash "$STACK/docker/offsite.sh" list
passed
said "^$older .*shifter-nightly"
as_cron "$TMP/pull.log" bash "$STACK/docker/offsite.sh" pull "$TMP/pulled" "$older"
passed
pulled=$(find "$TMP/pulled" -name shifter.sql.gz)
[ -n "$pulled" ] || die "the night that was asked for did not come back"
[ $(( ( $(date +%s) - $(date -r "$pulled" +%s) ) / 3600 )) -ge 72 ] || die "what came back is not the night that was asked for"

step "a wrong password fails the upload and makes no second repository"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='not the password'
$RESTIC_LINE
EOF
backup
failed
said 'offsite FAIL \(restic, exit 12\)'
not_said 'creating it'
not_said 'backup ok'
drill --offsite
failed
said 'FAIL the offsite copy could not be fetched'
status_is restore-drill-offsite FAIL

if [ -z "${RESTIC_BIN:-}" ]; then
  step "a restic that is not the pinned one is not installed"

  mv "$STACK/bin" "$TMP/bin.kept"
  mkdir -p "$TMP/garbled"
  cat > "$TMP/garbled/curl" <<'EOF'
#!/bin/bash
# Writes something that is not restic to wherever -o says.
while [ "$#" -gt 0 ]; do
  if [ "$1" = -o ]; then
    echo "not restic" > "$2"
  fi
  shift
done
EOF
  chmod +x "$TMP/garbled/curl"
  PATH="$TMP/garbled:$PATH" backup
  failed
  said 'has checksum [0-9a-f]+, not the pinned'
  said 'offsite FAIL \(restic'
  [ -z "$(find "$STACK/bin" -type f 2>/dev/null)" ] || die "something was installed all the same"
  rm -rf "${STACK:?}/bin"
  mv "$TMP/bin.kept" "$STACK/bin"
fi

# ==== The watch ====

step "with everything in order the watch has nothing to report"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='host-check'
$RESTIC_LINE
EOF
backup
passed
drill
passed
drill --offsite
passed
forget_watch
watch
passed
said 'watch: nothing to report'
[ "$(wc -l < "$STACK/status/watch.report" | tr -d ' ')" = 1 ] || die "the report has findings in it"
verdict
passed
said 'watch: nothing new to report'

step "and says nothing to the log while nothing changes"

watch
passed
[ ! -s "$LOG" ] || die "the watch wrote to its log with nothing new to say"

step "dumps with nowhere to go are a reminder: told once, then not again that week"

settings </dev/null
watch
passed
said 'watch: 0 problem\(s\), 1 reminder\(s\)'
reported '^~ offsite: not configured'
verdict
failed
said 'the server has something to report'
not_said 'offsite'
verdict
passed
watch
verdict
passed

step "a full disk is a problem: told for as long as it stays"

settings <<'EOF'
WATCH_DISK_PCT=0
EOF
watch
reported '^! disk: .* is [0-9]+% full \(the limit is 0%\)'
verdict
failed
not_said 'disk'
verdict
failed

step "a backup that failed is a problem"

settings <<'EOF'
OFFSITE_CMD='exit 3'
EOF
backup
failed
watch
reported '^! backup: the last run failed at .* \(the dumps are made, the offsite copy is not\)'
reported '^! offsite: the last upload failed at .* \(command, exit 3\)'
settings <<'EOF'
OFFSITE_CMD='true'
EOF
backup
passed
watch
not_reported '^! '

step "so is a newest dump that is a day and three hours old"

aged 27 "$(night)/shifter.sql.gz"
watch
reported '^! backup: the newest dump is 27 hours old \(the limit is 26\)'
good
watch
not_reported '^! '

step "so is a restore drill that failed, and one that has stopped running"

spoil shifter < "$TMP/cut.sql"
drill
failed
watch
reported '^! restore drill: FAILED at .* \(shifter: dump truncated'
good
drill
passed
watch
not_reported '^! '
sed -i.bak "s/^[0-9]* /$(( $(date +%s) - 9 * 86400 )) /" "$STACK/status/restore-drill" && rm -f "$STACK/status/restore-drill.bak"
watch
reported '^! restore drill: the last one that passed was 9 days ago \(the limit is 8\)'
drill
passed

# backdate <status file> <hours> — as if the job had written it that long ago.
backdate() { sed -i.bak "s/^[0-9]* /$(( $(date +%s) - $2 * 3600 )) /" "$1" && rm -f "$1.bak"; }

# seen_since <what> <hours> — as if the watch had first seen it that long ago.
seen_since() { echo "$(( $(date +%s) - $2 * 3600 ))" > "$STACK/status/$1.since"; }

step "an offsite copy that has stopped leaving is a problem, though the last word on it was ok"

# What a rollback to a backup.sh that knows nothing of the offsite copy
# leaves: dumps every night, and the last "offsite ok" never replaced.
backdate "$STACK/status/offsite" 27
watch
not_reported '^! offsite:'
seen_since offsite.command 27
watch
reported '^! offsite: nothing has left this machine for 27 hours \(the limit is 26\)'
backup
passed
watch
not_reported '^! '

step "an offsite drill is not late the day the offsite copy is set up"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='host-check'
$RESTIC_LINE
EOF
# The month of skipped drills before it.
echo "$(( $(date +%s) - 40 * 86400 )) $(days_ago 40)T06:23:00Z unset no offsite copy is configured" > "$STACK/status/restore-drill-offsite"
watch
not_reported 'offsite restore drill'
[ ! -e "$STACK/status/offsite.command.since" ] || die "the mark of the offsite command outlived it"
seen_since offsite.restic $(( 33 * 24 ))
watch
reported '^! offsite restore drill: it has not run for 33 days \(the limit is 32\)'
drill --offsite
passed
watch
not_reported '^! '
settings <<'EOF'
OFFSITE_CMD='true'
EOF

step "settings anybody on the box can read are a problem"

chmod 644 "$STACK/.backup.env"
watch
reported '^! settings: \.backup\.env can be read by every user'
chmod 600 "$STACK/.backup.env"

step "a container restarted without a release is an event: told once, kept in the report"

watch
not_reported 'containers:'
forget_watch
compose restart db
db_ready
watch
said '1 new event\(s\)'
reported '^\* [0-9T:Z-]+ containers: db was restarted without a release'
verdict
failed
verdict
passed
watch
reported '^\* [0-9T:Z-]+ containers: db was restarted without a release'
verdict
passed

step "a container that died and was brought back by Docker is an event too"

compose exec -T db sh -c 'kill -INT 1' </dev/null || true
sleep 3
db_ready
watch
reported '^\* [0-9T:Z-]+ containers: db stopped by itself and Docker restarted it \(1 time\(s\)\)'
verdict
failed
verdict
passed

step "a container left behind by \"compose run\" is not the service"

ONEOFF=host-check-oneoff-$$
compose run -T --name "$ONEOFF" db true </dev/null >/dev/null 2>&1 || die "the one-off container could not be run"
watch
not_reported '^! containers:'
[ "$(grep -c '^db|' "$STACK/status/watch.containers")" = 1 ] || die "the one-off container was taken for the service"
docker rm -f "$ONEOFF" >/dev/null

step "a container that is not running is a problem"

compose stop db
watch
reported '^! containers: db is not running'
verdict
failed

if command -v flock >/dev/null 2>&1; then
  step "and nobody's business while a release holds the lock"

  # Held until the file goes, and not for a fixed time: killing flock would
  # leave the command under it holding the lock, and every run of the watch
  # after this one would be skipping the containers for a reason of its own.
  : > "$TMP/release-held"
  # shellcheck disable=SC2016  # the "$1" is the inner shell's
  flock "$STACK/.release.lock" sh -c 'while [ -e "$1" ]; do sleep 0.2; done' held "$TMP/release-held" &
  HOLDER=$!
  sleep 1
  watch
  not_reported '^! containers:'
  rm -f "$TMP/release-held"
  wait "$HOLDER" 2>/dev/null || true
fi

compose start db
db_ready
watch
not_reported '^! '

step "the machine restarting is one event, not one per container"

forget_watch
mkdir -p "$HOST/proc"
echo '500000.00 400000.00' > "$HOST/proc/uptime"
watch
not_reported 'host:'
compose restart db
db_ready
echo '120.00 100.00' > "$HOST/proc/uptime"
watch
reported '^\* [0-9T:Z-]+ host: the server was restarted 2 minutes ago'
not_reported 'containers:'
rm -rf "${HOST:?}/proc"

step "an operating system not upgraded for a month is a reminder; a kernel upgraded and not booted is a problem"

forget_watch
mkdir -p "$HOST/var/log" "$HOST/usr/lib/modules/0.0.0-not-this-one"
cat > "$HOST/var/log/pacman.log" <<EOF
[$(days_ago 90)T04:00:00+0000] [PACMAN] starting full system upgrade
[$(days_ago 45)T04:00:00+0000] [PACMAN] starting full system upgrade
[$(days_ago 3)T04:00:00+0000] [ALPM] installed something (1.0-1)
EOF
watch
reported '^~ host: the last full system upgrade was 45 days ago \(the limit is 30'
reported '^! host: the running kernel is no longer the installed one'
echo "[$(days_ago 2)T04:00:00+0000] [PACMAN] starting full system upgrade" >> "$HOST/var/log/pacman.log"
mkdir -p "$HOST/usr/lib/modules/$(uname -r)"
watch
not_reported 'host:'
rm -rf "${HOST:?}/var" "${HOST:?}/usr"

step "and where the packages are dpkg's, the reminder is read from dpkg"

mkdir -p "$HOST/var/lib/dpkg" "$HOST/var/run"
echo 'Package: something' > "$HOST/var/lib/dpkg/status"
aged $(( 45 * 24 )) "$HOST/var/lib/dpkg/status"
watch
reported '^~ host: no package has been installed or upgraded for 45 days \(the limit is 30'
touch "$HOST/var/lib/dpkg/status" "$HOST/var/run/reboot-required"
watch
not_reported 'no package has been installed'
reported '^~ host: an upgrade is waiting for a reboot'
rm -rf "${HOST:?}/var"

step "a limit that is not a number is a problem, and the usual one is used"

settings <<'EOF'
WATCH_BACKUP_HOURS='a day'
EOF
watch
reported "^! settings: WATCH_BACKUP_HOURS is 'a day', not a whole number; 26 is used"
not_reported '^! backup:'
settings <<'EOF'
OFFSITE_CMD='true'
EOF

# ==== Certificates ====

step "a certificate with five days left is a problem, for the watch and for the probe from outside"

TLS_PORT=$(free_port)
PORTS=${PORTS#* }
openssl req -x509 -newkey rsa:2048 -nodes -subj /CN=host-check -days 5 \
  -keyout "$TMP/soon.key" -out "$TMP/soon.pem" >/dev/null 2>&1
openssl req -x509 -newkey rsa:2048 -nodes -subj /CN=host-check -days 90 \
  -keyout "$TMP/later.key" -out "$TMP/later.pem" >/dev/null 2>&1

serve_tls() {
  [ -z "$TLS_PID" ] || { kill "$TLS_PID" 2>/dev/null || true; wait "$TLS_PID" 2>/dev/null || true; }
  openssl s_server -accept "127.0.0.1:$TLS_PORT" -cert "$TMP/$1.pem" -key "$TMP/$1.key" -quiet >/dev/null 2>&1 &
  TLS_PID=$!
  sleep 1
}

sed -i.bak "s/^SITE_ADDRESS=.*/SITE_ADDRESS=127.0.0.1:$TLS_PORT, :80/" "$STACK/.env" && rm -f "$STACK/.env.bak"

serve_tls soon
watch
reported "^! certificate: the one for 127.0.0.1 runs out within 14 days"
as_cron "$TMP/certificate.log" bash "$ROOT/scripts/certificate-check.sh" 14 "127.0.0.1:$TLS_PORT"
failed
said "127.0.0.1:$TLS_PORT: runs out within 14 days"

step "and one with ninety is not"

serve_tls later
watch
not_reported 'certificate:'
as_cron "$TMP/certificate.log" bash "$ROOT/scripts/certificate-check.sh" 14 "127.0.0.1:$TLS_PORT"
passed
said "127.0.0.1:$TLS_PORT: good until "

step "a certificate that cannot be read is not a pass from outside"

kill "$TLS_PID" 2>/dev/null || true
wait "$TLS_PID" 2>/dev/null || true
TLS_PID=
LOG=$TMP/certificate.log
CODE=0
CERTIFICATE_CHECK_PAUSE=0 bash "$ROOT/scripts/certificate-check.sh" 14 "127.0.0.1:$TLS_PORT" > "$LOG" 2>&1 || CODE=$?
failed
said "127.0.0.1:$TLS_PORT: no certificate could be read"
sed -i.bak "s/^SITE_ADDRESS=.*/SITE_ADDRESS=:80/" "$STACK/.env" && rm -f "$STACK/.env.bak"

# ==== Pings ====

step "with addresses to ping, each job says how it ended"

PING_PORT=$(free_port)
python3 - "$PING_PORT" "$TMP/pings" <<'PY' &
import http.server, sys

class Handler(http.server.BaseHTTPRequestHandler):
    def take(self):
        length = int(self.headers.get('Content-Length') or 0)
        body = self.rfile.read(length).decode('utf-8', 'replace') if length else ''
        with open(sys.argv[2], 'a') as out:
            out.write('%s %s\n' % (self.command, self.path))
            for line in body.splitlines():
                out.write('  | %s\n' % line)
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b'OK')

    do_GET = do_POST = take

    def log_message(self, *args):
        pass

http.server.HTTPServer(('127.0.0.1', int(sys.argv[1])), Handler).serve_forever()
PY
PINGS_PID=$!
sleep 1

pinged() { grep -E -q -- "$1" "$TMP/pings" || die "no ping matching: $1 — got: $(cat "$TMP/pings" 2>/dev/null)"; }

PING="http://127.0.0.1:$PING_PORT"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='host-check'
$RESTIC_LINE
BACKUP_PING_URL='$PING/backup'
RESTORE_DRILL_PING_URL='$PING/drill/'
OFFSITE_DRILL_PING_URL='$PING/offsite-drill'
WATCH_PING_URL='$PING/watch'
EOF
: > "$TMP/pings"
forget_watch
backup
passed
not_said "$PING"
drill
passed
drill --offsite
passed
watch
passed
pinged '^GET /backup$'
pinged '^GET /drill$'
pinged '^GET /offsite-drill$'
pinged '^GET /watch$'
! grep -q fail "$TMP/pings" || die "a job that passed pinged a failure"
[ "$(grep -c '^GET ' "$TMP/pings")" = 4 ] || die "four jobs ran and did not ping once each: $(cat "$TMP/pings")"

step "and a failure carries what was said"

settings <<EOF
OFFSITE_CMD='exit 9'
WATCH_DISK_PCT=0
BACKUP_PING_URL='$PING/backup'
RESTORE_DRILL_PING_URL='$PING/drill'
WATCH_PING_URL='$PING/watch'
EOF
: > "$TMP/pings"
backup
failed
spoil shifter < "$TMP/cut.sql"
drill
failed
good
watch
passed
pinged '^POST /backup/fail$'
pinged '  \| .*offsite FAIL \(command, exit 9\)'
pinged '^POST /drill/fail$'
pinged '  \| .*FAIL shifter: dump truncated'
pinged '^POST /watch/fail$'
pinged '  \| ! disk: '

step "a ping that cannot be delivered changes no result"

kill "$PINGS_PID" 2>/dev/null || true
wait "$PINGS_PID" 2>/dev/null || true
PINGS_PID=
settings <<EOF
OFFSITE_CMD='true'
BACKUP_PING_URL='$PING/backup'
RESTORE_DRILL_PING_URL='$PING/drill'
WATCH_PING_URL='$PING/watch'
EOF
backup
passed
said 'backup ok'
said 'the ping could not be delivered'
not_said "$PING"
drill
passed
said 'PASS restore drill'
said 'the ping could not be delivered'

step "one \"all is well\" that did not arrive is not worth a word, and three in a row are"

for _ in first second third; do
  watch
  passed
  status_is watch-ping FAIL
done
not_reported 'alerts:'
watch
reported '^! alerts: the ping to WATCH_PING_URL could not be delivered'

step "a finding that did not get through is said again by the very next run"

rm -f "$STACK/status/watch-ping" "$STACK/status/watch.ping-missed"
settings <<EOF
WATCH_DISK_PCT=0
WATCH_PING_URL='$PING/watch'
EOF
watch
reported '^! disk: '
not_reported 'alerts:'
watch
reported '^! alerts: the ping to WATCH_PING_URL could not be delivered'

step "with no report at all, the verdict says the watch has never run"

mv "$STACK/status/watch.report" "$TMP/report.kept"
verdict
failed
said 'watch: no report yet'
mv "$TMP/report.kept" "$STACK/status/watch.report"

step "the verdict is only as good as the report is fresh"

aged 1 "$STACK/status/watch.report"
verdict
failed
said 'the last report is 6[0-9] minutes old'

# ==== Setting a server up ====

# part <heading> <the heading after it> — those lines of docker/bootstrap.sh.
# It is one file because it is copied to a machine that has nothing else yet,
# and it needs root from its first line to its last, so what can be run here
# is run a part at a time.
part() { sed -n "/^# ==== $1 ====\$/,/^# ==== $2 ====\$/p" "$ROOT/docker/bootstrap.sh"; }

SSHD=$(command -v sshd || true)

if [ -z "$SSHD" ] && [ -x /usr/sbin/sshd ]; then
  SSHD=/usr/sbin/sshd
fi

ETC=$TMP/etc
mkdir -p "$ETC/ssh" "$TMP/setup-bin"

if [ -n "$SSHD" ]; then
  ssh-keygen -q -t ed25519 -N '' -f "$ETC/ssh/host_key"
  echo "HostKey $ETC/ssh/host_key" > "$ETC/ssh/sshd_config"
  "$SSHD" -T -f "$ETC/ssh/sshd_config" >/dev/null 2>&1 || SSHD=
fi

if [ -z "$SSHD" ]; then
  step "bootstrap's sshd part: skipped, there is no sshd here that will read a configuration"

  # Somebody's laptop may have none. A runner has, and there a part that
  # was skipped is a check nobody knows did not happen.
  [ -z "${CI:-}" ] || die "there is no sshd on the runner to ask"
else
  # The real sshd, asked what it would do with the files the script wrote;
  # systemd and fail2ban only have to be seen being called.
  cat > "$TMP/setup-bin/sshd" <<EOF
#!/bin/sh
exec "$SSHD" "\$@"
EOF
  cat > "$TMP/setup-bin/systemctl" <<EOF
#!/bin/sh
echo "\$*" >> "$TMP/systemctl.calls"
EOF
  cat > "$TMP/setup-bin/fail2ban-client" <<EOF
#!/bin/sh
[ -f "$TMP/jail-is-up" ]
EOF
  # The script waits for the jail a second at a time; here it need not.
  printf '#!/bin/sh\nexit 0\n' > "$TMP/setup-bin/sleep"
  chmod +x "$TMP/setup-bin"/*

  part 'A key to come back in with' 'Which distribution' > "$TMP/bootstrap-key.sh"
  part 'SSH' 'Swap' > "$TMP/bootstrap-ssh.sh"
  [ -s "$TMP/bootstrap-key.sh" ] && [ -s "$TMP/bootstrap-ssh.sh" ] || die "bootstrap.sh no longer has the headings this reads it by"

  # bootstrap <part> — that part, under the options the whole script sets.
  bootstrap() {
    LOG=$TMP/bootstrap.log
    CODE=0
    env -i PATH="$TMP/setup-bin:$PATH" DEPLOY_USER=deploy ROOT_KEYS="$TMP/authorized_keys" \
      SSHD_CONFIG="$ETC/ssh/sshd_config" SSHD_DROPIN_DIR="$ETC/ssh/sshd_config.d" FAIL2BAN_DIR="$ETC/fail2ban" \
      bash -euo pipefail "$TMP/bootstrap-$1.sh" > "$LOG" 2>&1 || CODE=$?
    sed 's/^/   /' "$LOG"
  }

  # sshd_says <login> <line> — what sshd would do for that login, from outside.
  sshd_says() {
    "$SSHD" -T -f "$ETC/ssh/sshd_config" -C "user=$1,host=example.invalid,addr=203.0.113.1,laddr=203.0.113.2,lport=22" \
      | grep -E -qx "$2" || die "for $1 sshd does not say: $2"
  }

  # sshd_config <lines...> — a main file with those lines, and no other files.
  sshd_config() {
    rm -rf "$ETC/ssh/sshd_config.d" "$ETC/fail2ban"
    { echo "HostKey $ETC/ssh/host_key"; printf '%s\n' "$@"; } > "$ETC/ssh/sshd_config"
  }

  step "bootstrap stops before changing anything when there is no key to come back in with"

  : > "$TMP/authorized_keys"
  bootstrap key
  failed
  said 'нет ключей'
  echo 'a line that is there, and is no key' > "$TMP/authorized_keys"
  bootstrap key
  failed
  said 'нет ключей'
  ssh-keygen -q -t ed25519 -N '' -C host-check -f "$TMP/login_key"
  cat "$TMP/login_key.pub" > "$TMP/authorized_keys"
  bootstrap key
  passed

  step "bootstrap leaves sshd with keys only: a main file that allows passwords and includes nothing"

  touch "$TMP/jail-is-up"
  sshd_config 'PasswordAuthentication yes' 'KbdInteractiveAuthentication yes'
  bootstrap ssh
  passed
  sshd_says root 'passwordauthentication no'
  sshd_says root 'kbdinteractiveauthentication no'
  sshd_says root 'permitrootlogin (prohibit-password|without-password)'
  sshd_says deploy 'passwordauthentication no'
  [ "$(awk '!/^[[:space:]]*(#|$)/ { print; exit }' "$ETC/ssh/sshd_config")" = "Include $ETC/ssh/sshd_config.d/*.conf" ] \
    || die "the directory is not the first thing the main file includes"
  grep -q '^enabled = true$' "$ETC/fail2ban/jail.d/shifter.local" || die "there is no sshd jail"
  grep -q '^restart fail2ban$' "$TMP/systemctl.calls" || die "fail2ban was not restarted to read its jail"

  step "and the same when another file in the directory allows them, and the include comes last"

  sshd_config 'PasswordAuthentication yes' "Include $ETC/ssh/sshd_config.d/*.conf"
  mkdir -p "$ETC/ssh/sshd_config.d"
  echo 'PasswordAuthentication yes' > "$ETC/ssh/sshd_config.d/50-cloud-init.conf"
  bootstrap ssh
  passed
  sshd_says root 'passwordauthentication no'
  sshd_says deploy 'kbdinteractiveauthentication no'
  [ "$(grep -c -i '^include ' "$ETC/ssh/sshd_config")" = 1 ] || die "the directory is included more than once"

  step "a second run changes nothing"

  cp "$ETC/ssh/sshd_config" "$TMP/sshd_config.first"
  bootstrap ssh
  passed
  cmp -s "$ETC/ssh/sshd_config" "$TMP/sshd_config.first" || die "the second run rewrote the main file"

  step "bootstrap fails when what sshd would do for one of the logins is not what was written"

  sshd_config 'PasswordAuthentication no' 'Match User root' '    PasswordAuthentication yes'
  bootstrap ssh
  failed
  said 'итоговая конфигурация sshd для root не та: в ней нет «passwordauthentication no»'

  sshd_config 'Match User root' '    PermitRootLogin yes'
  bootstrap ssh
  failed
  said 'итоговая конфигурация sshd для root не та: в ней нет «permitrootlogin '

  step "a configuration sshd will not take is put back as it was"

  sshd_config 'PasswordAuthentication yes' 'NoSuchKeyword yes'
  cp "$ETC/ssh/sshd_config" "$TMP/sshd_config.first"
  bootstrap ssh
  failed
  said 'всё возвращено как было'
  cmp -s "$ETC/ssh/sshd_config" "$TMP/sshd_config.first" || die "the main file was not put back"
  [ ! -e "$ETC/ssh/sshd_config.d/00-shifter.conf" ] || die "the file sshd refused was left in place"

  step "and so is the file of its own, when there was one"

  sshd_config 'PasswordAuthentication yes' 'NoSuchKeyword yes'
  mkdir -p "$ETC/ssh/sshd_config.d"
  printf '%s\n' '# as somebody left it' 'PasswordAuthentication no' > "$ETC/ssh/sshd_config.d/00-shifter.conf"
  cp "$ETC/ssh/sshd_config.d/00-shifter.conf" "$TMP/ours.first"
  bootstrap ssh
  failed
  said 'всё возвращено как было'
  cmp -s "$ETC/ssh/sshd_config.d/00-shifter.conf" "$TMP/ours.first" || die "the file that was there before was not put back"

  step "bootstrap fails when fail2ban does not bring the jail up"

  rm -f "$TMP/jail-is-up"
  sshd_config 'PasswordAuthentication yes'
  bootstrap ssh
  failed
  said 'fail2ban не поднял jail sshd'
fi

# ==== A release ====

step "a release puts four lines in the crontab, once each, for scripts that shipped, and leaves other lines alone"

mkdir -p "$TMP/release-bin" "$TMP/home"

cat > "$TMP/release-bin/crontab" <<EOF
#!/bin/bash
# "crontab -l" prints what the last "crontab -" was given. Taken whole before
# it replaces anything, as cron's own does: release.sh pipes the one into the
# other.
if [ "\${1:-}" = -l ]; then
  cat "$TMP/crontab"
else
  cat > "$TMP/crontab.new"
  mv "$TMP/crontab.new" "$TMP/crontab"
fi
EOF

# Enough of docker for docker/release.sh to reach its end: every command
# succeeds, the proxy has the Caddyfile that was shipped, the app is healthy.
cat > "$TMP/release-bin/docker" <<EOF
#!/bin/bash
case " \$* " in
  *' exec -T proxy cat '*) cat "$STACK/docker/Caddyfile" ;;
  *' ps --format '*) echo 'shifter Up 3 seconds (healthy)' ;;
esac
EOF

if ! command -v flock >/dev/null 2>&1; then
  printf '#!/bin/sh\nexit 0\n' > "$TMP/release-bin/flock"
fi

chmod +x "$TMP/release-bin"/*

cat > "$TMP/crontab" <<'EOF'
MAILTO=""
5 4 * * * /usr/local/bin/somebody-elses-job
17 3 * * * /opt/shifter/docker/backup.sh >> /opt/shifter/backups/backup.log 2>&1 # shifter-backup
41 5 * * 1 /opt/shifter/docker/restore-drill.sh >> /opt/shifter/backups/restore-drill.log 2>&1 # shifter-restore-drill
EOF

chmod -x "$STACK"/docker/*.sh

for _ in first second; do
  HOME="$TMP/home" PATH="$TMP/release-bin:$PATH" as_cron "$TMP/release.log" bash "$STACK/docker/release.sh" 0123456789abcdef0123456789abcdef01234567
  passed
  said 'healthy: 0123456789abcdef0123456789abcdef01234567'
done

[ "$(wc -l < "$TMP/crontab" | tr -d ' ')" = 6 ] || die "the crontab has $(wc -l < "$TMP/crontab" | tr -d ' ') lines, not six: $(cat "$TMP/crontab")"
grep -q -x 'MAILTO=""' "$TMP/crontab" || die "a line that is not ours went missing"
grep -q -x '5 4 \* \* \* /usr/local/bin/somebody-elses-job' "$TMP/crontab" || die "a line that is not ours went missing"

for tag in shifter-backup shifter-restore-drill shifter-restore-drill-offsite shifter-watch; do
  [ "$(grep -c "# $tag\$" "$TMP/crontab")" = 1 ] || die "the crontab does not have exactly one line for $tag"

  script=$(grep "# $tag\$" "$TMP/crontab" | awk '{ print $6 }')
  [ -x "$STACK/docker/$(basename "$script")" ] || die "the crontab runs $script, which did not ship or cannot be run"
done

printf '\nEvery case held.\n'
