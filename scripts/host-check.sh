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

# The dump as backup.sh made it, put back after each case that spoiled it.
good() { cp "$GOOD/shifter.sql.gz" "$(night)/"; }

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

# mode_of <path> — its permission bits in octal, on Linux and on a Mac.
mode_of() { stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1"; }

# no_wider <path> <mode> — dies when the path grants anything that mode does not.
no_wider() {
  local mode

  mode=$(mode_of "$1")
  [ $(( 8#$mode & ~8#$2 & 8#777 )) -eq 0 ] || die "$1 is $mode, wider than $2"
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

step "the database drops a connection whose peer is gone within minutes, so the bot's lock goes with it"
# Over TCP: on the Unix socket these settings read 0, there being no TCP.
keepalive=$(db shifter -h 127.0.0.1 -c "SELECT current_setting('tcp_keepalives_idle') || ' ' || current_setting('tcp_keepalives_interval') || ' ' || current_setting('tcp_keepalives_count')" </dev/null)
[ "$keepalive" = "60 10 6" ] || die "tcp_keepalives idle/interval/count are $keepalive, not 60 10 6"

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

# Some other database, whole and finished, with two tables in it: what a
# dump that is not this one looks like. Releases before the sessions moved
# into shifter kept them in a database of this shape.
ask postgres 'CREATE DATABASE host_check_other'
db host_check_other <<'SQL'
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

[ -s "$(night)/shifter.sql.gz" ] || die "the night has no dump in it"
[ ! -e "$(night)/tokens.sql.gz" ] || die "the night has a dump of a database that is not there any more"

cp "$(night)/shifter.sql.gz" "$GOOD/"
gzip -dc < "$GOOD/shifter.sql.gz" > "$GOOD/shifter.sql"
dump_of host_check_other > "$GOOD/other.sql"
ask postgres 'DROP DATABASE host_check_other'

step "the night and its dump are for the deploy user and the group of backups/: 750 and 640"

no_wider "$(night)" 750
no_wider "$(night)/shifter.sql.gz" 640
no_wider "$STACK/backups" 750

step "what was there before the rule is closed to other users by the next run"

mkdir -p "$STACK/backups/mine"
echo 'somebody'"'"'s own copy' > "$STACK/backups/mine/copy.sql"
chmod 755 "$STACK/backups/mine" "$STACK/backups"
chmod 644 "$STACK/backups/mine/copy.sql" "$(night)/shifter.sql.gz"
backup
passed
no_wider "$STACK/backups" 750
no_wider "$STACK/backups/mine" 750
no_wider "$STACK/backups/mine/copy.sql" 640
no_wider "$(night)/shifter.sql.gz" 640
[ -f "$STACK/backups/mine/copy.sql" ] || die "somebody's own copy was removed"
rm -rf "$STACK/backups/mine"

step "a link in backups/ is left alone, and so is what it points at"

echo 'somebody else'"'"'s' > "$TMP/outside.txt"
chmod 644 "$TMP/outside.txt"
ln -s "$TMP/outside.txt" "$STACK/backups/a-link"
backup
passed
[ "$(mode_of "$TMP/outside.txt")" = 644 ] || die "the file a link points at was changed: $(mode_of "$TMP/outside.txt")"
not_said 'could not be closed'
rm -f "$STACK/backups/a-link"

step "a user for the second road outside the group of backups/ is told of in the log; one inside it is not"

as_cron "$STACK/backups/backup.log" PULL_USER=nobody "$STACK/docker/backup.sh"
passed
said 'pull: nobody is not in the group of .* and cannot read tonight.s dumps'
as_cron "$STACK/backups/backup.log" PULL_USER="$(id -un)" "$STACK/docker/backup.sh"
passed
not_said 'pull: '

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
# Whole, finished, and not this database: the two tables of another one.
fake_docker "$TMP/small" 0 "cat '$GOOD/other.sql'"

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

step "nights older than a fortnight go, and a drill's leftovers; whatever else is under backups/ stays"

mkdir -p "$STACK/backups/2020-01-01" "$STACK/backups/.drill.killed" "$STACK/backups/somebody-elses"
echo old > "$STACK/backups/2020-01-01/shifter.sql.gz"
echo theirs > "$STACK/backups/somebody-elses/copy.sql.gz"
aged 400 "$STACK/backups/2020-01-01" "$STACK/backups/.drill.killed" "$STACK/backups/somebody-elses"
backup
passed
[ ! -e "$STACK/backups/2020-01-01" ] || die "a night from long ago was kept"
[ ! -e "$STACK/backups/.drill.killed" ] || die "a drill's working directory from long ago was kept"
[ -s "$STACK/backups/somebody-elses/copy.sql.gz" ] || die "a directory that is not a night was removed"
rm -rf "${STACK:?}/backups/somebody-elses"

# ==== The restore drill ====

step "an honest dump passes, counted and compared"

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
said 'PASS restore drill \(local dumps of '
status_is restore-drill ok
no_scratch

step "rows deleted since the dump are not a failure"

db shifter <<'SQL'
DELETE FROM "Users" WHERE "Login" = 'leaving';
SQL
drill
passed
said 'ok shifter\.Users: live 2, restored 3'
said 'ok shifter\.Locations: live 2, restored 3'
said 'ok shifter\.DayShifts: live 4, restored 5'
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

step "dumps three days old fail the drill"

good
aged 73 "$(night)/shifter.sql.gz"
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

aged 73 "$(night)/shifter.sql.gz"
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

# ==== The second road: fetched from outside ====

# A server of its own, with the nights in it that backup.sh makes: a finished
# one is a directory with shifter.sql.gz in it, one still being written has a
# shifter.sql.gz.part. scripts/pull-backup.sh fetches from it through an ssh
# that does to the request what sshd does for a key whose line in
# authorized_keys has command= in it: runs that command, whatever was asked,
# with what was asked in SSH_ORIGINAL_COMMAND.
SERVE=$TMP/serve
PULLED=$TMP/pulled-nights
mkdir -p "$SERVE/docker" "$SERVE/backups" "$TMP/pull-bin" "$TMP/pull-home"
cp "$ROOT/docker/pull-serve.sh" "$SERVE/docker/"

step "the key's line in authorized_keys runs one script, and grants nothing else"

ssh-keygen -q -t ed25519 -N '' -C shifter-pull -f "$TMP/pull-key"
as_cron "$TMP/grant.log" bash "$ROOT/scripts/pull-backup.sh" grant "$TMP/pull-key.pub" "$SERVE"
passed
head -n 1 "$TMP/grant.log" > "$TMP/pull-authorized_keys"
said "^restrict,command=\"bash $SERVE/docker/pull-serve.sh\" ssh-ed25519 [A-Za-z0-9+/=]+ shifter-pull\$"

# A second key in the file would come out with no restriction in front of it.
cat "$TMP/pull-key.pub" "$TMP/pull-key.pub" > "$TMP/two-keys.pub"
as_cron "$TMP/grant.log" bash "$ROOT/scripts/pull-backup.sh" grant "$TMP/two-keys.pub" "$SERVE"
failed
said 'has more than one line'
not_said '^ssh-'
as_cron "$TMP/grant.log" bash "$ROOT/scripts/pull-backup.sh" grant "$TMP/pull-key.pub" '/opt/shifter; sh'
failed
said 'is not a plain absolute path'

cat > "$TMP/pull-bin/ssh" <<EOF
#!/bin/bash
# ssh's own options, and then the destination, are not the server's to see.
while [ "\$#" -gt 0 ]; do
  case \$1 in
    -o | -i | -p) shift 2 ;;
    -*) shift ;;
    *) break ;;
  esac
done
shift

forced=\$(sed -n 's/^restrict,command="\\(.*\\)" ssh-.*/\\1/p' "\${PULL_KEYS:-$TMP/pull-authorized_keys}")
[ -n "\$forced" ] || { echo "no command= in the key's line" >&2; exit 1; }
cd "$TMP/pull-home" && exec env -i PATH="\$PATH" SSH_ORIGINAL_COMMAND="\$*" sh -c "\$forced"
EOF
chmod +x "$TMP/pull-bin/ssh"

# The ssh's settings go through as_cron's empty environment by name.
pull() {
  as_cron "$TMP/pull.log" PULL_SSH="$TMP/pull-bin/ssh" PULL_KEYS="${PULL_KEYS:-$TMP/pull-authorized_keys}" \
    PULL_MAX_DAYS="${PULL_MAX_DAYS:-2}" bash "$ROOT/scripts/pull-backup.sh" --from shifter-pull@server --to "$PULLED" "$@"
}

# served <night> <complete|partial|cut> — a night on the server.
served() {
  mkdir -p "$SERVE/backups/$1"

  case $2 in
    complete) cp "$GOOD/shifter.sql.gz" "$SERVE/backups/$1/" ;;
    partial) head -c 2000 "$GOOD/shifter.sql.gz" > "$SERVE/backups/$1/shifter.sql.gz.part" ;;
    cut) head -n 40 "$GOOD/shifter.sql" | gzip -c > "$SERVE/backups/$1/shifter.sql.gz" ;;
  esac
}

TWO_AGO=$(days_ago 2)
YESTERDAY=$(days_ago 1)
TODAY=$(days_ago 0)

step "the last finished night is fetched, whole; one still being written is left where it is"

served "$TWO_AGO" complete
served "$YESTERDAY" complete
served "$TODAY" partial
cp "$GOOD/shifter.sql.gz" "$SERVE/backups/$YESTERDAY/shifter.sql.gz.part"
pull
passed
said "^pull-backup ok: night $YESTERDAY from shifter-pull@server, [0-9]+ tables, [0-9]+ KB; 1 night\\(s\\) kept in "
said "skipping $TODAY: not finished on the server"
cmp -s "$PULLED/$YESTERDAY/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "what was fetched is not the night's dump"
[ -z "$(find "$PULLED" -name '*.part')" ] || die "a dump that was still being written came along"
[ ! -e "$PULLED/$TODAY" ] || die "the night still being written was kept"
[ "$(tail -n 1 "$LOG" | cut -d: -f1)" = "pull-backup ok" ] || die "the last line is not the summary"

step "a night with the modes backup.sh gives it is fetched all the same, and kept as closely"

rm -rf "${SERVE:?}/backups/$YESTERDAY"
served "$YESTERDAY" complete
chmod "$(mode_of "$(night)")" "$SERVE/backups/$YESTERDAY"
chmod "$(mode_of "$(night)/shifter.sql.gz")" "$SERVE/backups/$YESTERDAY/shifter.sql.gz"
no_wider "$SERVE/backups/$YESTERDAY" 750
no_wider "$SERVE/backups/$YESTERDAY/shifter.sql.gz" 640
pull
passed
cmp -s "$PULLED/$YESTERDAY/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "what was fetched is not the night's dump"
no_wider "$PULLED/$YESTERDAY" 700
no_wider "$PULLED/$YESTERDAY/shifter.sql.gz" 600

step "a run that finds another still going says so in its summary, with its own code, and leaves the other's lock"

ln -s "$$" "$PULLED/.pull.lock"
pull
[ "$CODE" -eq 75 ] || die "it exited $CODE, and should have exited 75"
said "^pull-backup FAIL: another run \\($$\\) is still going in "
[ "$(tail -n 1 "$LOG" | cut -d: -f1)" = "pull-backup FAIL" ] || die "the last line is not the summary"
[ "$(readlink "$PULLED/.pull.lock")" = "$$" ] || die "the other run's lock was taken away"
rm -f "$PULLED/.pull.lock"

step "the nights kept here are the newest few, and nothing that is not a night is touched"

for day in 9 8 7 6; do
  mkdir -p "$PULLED/$(days_ago "$day")"
done
mkdir -p "$PULLED/mine"
pull --keep 3
passed
said '3 night\(s\) kept'
[ -d "$PULLED/$YESTERDAY" ] && [ -d "$PULLED/$(days_ago 6)" ] && [ -d "$PULLED/$(days_ago 7)" ] \
  || die "the newest three nights are not the ones kept: $(ls "$PULLED")"
[ ! -e "$PULLED/$(days_ago 8)" ] || die "a fourth night was kept"
[ -d "$PULLED/mine" ] || die "a directory that is not a night was removed"

step "the night just fetched is kept, whatever newer nights are already here"

mkdir -p "$PULLED/$TODAY"
pull --keep 1
passed
[ -f "$PULLED/$YESTERDAY/shifter.sql.gz" ] || die "the night just fetched was pruned: $(ls "$PULLED")"

step "a night dated in the future is not kept, and pushes no night out"

served 2099-01-01 complete
pull --keep 1
failed
said '^pull-backup FAIL: the server.s newest night, 2099-01-01, is dated [0-9]+ days ahead'
[ ! -e "$PULLED/2099-01-01" ] || die "the night from the future was kept"
[ -f "$PULLED/$YESTERDAY/shifter.sql.gz" ] || die "a night was pushed out"
rm -rf "$SERVE/backups/2099-01-01"

step "a night that is cut short is not kept, and what was here before stays"

rm -rf "$SERVE/backups/$TODAY"
served "$TODAY" cut
pull
failed
said "^pull-backup FAIL: the night $TODAY is not whole: shifter.sql.gz is cut short"
[ ! -e "$PULLED/$TODAY" ] || die "the night that was cut short was kept"
cmp -s "$PULLED/$YESTERDAY/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "the night already here was touched"
[ -z "$(find "$PULLED" -mindepth 1 -maxdepth 1 -name '.pull.*')" ] || die "the failed fetch left its leftovers: $(ls -a "$PULLED")"

step "a server whose newest night is too old fails, though the night is fetched; the limit can come from the environment"

rm -rf "$SERVE/backups/$TODAY"
PULL_MAX_DAYS=0 pull
failed
said "^pull-backup FAIL: the newest finished night on the server is 1 days old \\(the limit is 0\\)"
[ -f "$PULLED/$YESTERDAY/shifter.sql.gz" ] || die "the old night was not kept"

step "a server that cannot be reached fails, and says which"

PULL_KEYS=/dev/null pull
failed
said '^pull-backup FAIL: the server could not be asked for its nights \(shifter-pull@server\)'

step "what the server sends is looked at before it is unpacked: a link is not a dump"

mkdir -p "$TMP/evil/docker" "$TMP/evil/tar"
ln -s /etc/hosts "$TMP/evil/tar/shifter.sql.gz"
cat > "$TMP/evil/docker/serve.sh" <<EOF
#!/bin/sh
case "\$SSH_ORIGINAL_COMMAND" in
  nights) echo "$TODAY complete" ;;
  *) cd "$TMP/evil/tar" && tar -cf - * ;;
esac
EOF
echo "restrict,command=\"sh $TMP/evil/docker/serve.sh\" $(cat "$TMP/pull-key.pub")" > "$TMP/evil-keys"
PULL_KEYS=$TMP/evil-keys pull
failed
said "the night $TODAY came as something other than its dumps"
[ ! -e "$PULLED/$TODAY" ] || die "what came was unpacked all the same"

step "and so is a plain file whose name only ends like a dump's"

rm -f "$TMP/evil/tar/shifter.sql.gz"
cp "$GOOD/shifter.sql.gz" "$TMP/evil/tar/shifter.sql.gz"
cp "$GOOD/shifter.sql.gz" "$TMP/evil/tar/x shifter.sql.gz"
PULL_KEYS=$TMP/evil-keys pull
failed
said "the night $TODAY came as something other than its dumps"
[ ! -e "$PULLED/$TODAY" ] || die "what came was unpacked all the same"

step "a night larger than the limit is cut off where the limit is, and nothing of it is kept"

pull --max-mb 1
passed
cat > "$TMP/evil/docker/endless.sh" <<EOF2
#!/bin/sh
case "\$SSH_ORIGINAL_COMMAND" in
  nights) echo "$TODAY complete" ;;
  *) cat /dev/zero ;;
esac
EOF2
echo "restrict,command=\"sh $TMP/evil/docker/endless.sh\" $(cat "$TMP/pull-key.pub")" > "$TMP/endless-keys"
PULL_KEYS=$TMP/endless-keys pull --max-mb 1
failed
said "^pull-backup FAIL: the night $TODAY is larger than 1 MB \\(--max-mb\\); nothing here was changed"
[ ! -e "$PULLED/$TODAY" ] || die "the night that was too large was kept"
[ -z "$(find "$PULLED" -mindepth 1 -maxdepth 1 -name '.pull.*')" ] || die "the cut-off fetch left its leftovers: $(ls -a "$PULLED")"
cmp -s "$PULLED/$YESTERDAY/shifter.sql.gz" "$GOOD/shifter.sql.gz" || die "the night already here was touched"

step "a list of nights, or a stderr, that goes on without end is cut off, and the run fails with its summary"

cat > "$TMP/evil/docker/chatty.sh" <<EOF2
#!/bin/sh
tr '\\000' x < /dev/zero >&2 &
case "\$SSH_ORIGINAL_COMMAND" in
  nights) yes "$TODAY complete" ;;
  *) cat /dev/zero ;;
esac
EOF2
echo "restrict,command=\"sh $TMP/evil/docker/chatty.sh\" $(cat "$TMP/pull-key.pub")" > "$TMP/chatty-keys"
PULL_KEYS=$TMP/chatty-keys pull
failed
# Not at the start of a line: what the server said has no newline of its own.
said 'pull-backup FAIL: the server could not be asked for its nights'
[ "$(wc -c < "$LOG" | tr -d ' ')" -lt 200000 ] || die "the log took in $(wc -c < "$LOG") bytes of what the server said"
[ ! -e "$PULLED/$TODAY" ] || die "something of it was kept"

step "a server whose backups/ this user cannot open says so, rather than that it has no nights"

chmod 000 "$SERVE/backups"
pull
chmod 755 "$SERVE/backups"
failed
said "pull-serve: .* cannot read .*backups"

step "numbers with a leading zero are read in base ten"

pull --keep 08 --max-mb 010
passed

step "the key can read the nights and nothing else: no command of its own, no path out, no write, no delete"

# Everything on the server side, with its contents, before and after.
served_state() { (cd "$SERVE" && find . | sort && find . -type f -exec cksum {} + | sort); }
served_state > "$TMP/served.before"

refused() {
  as_cron "$TMP/refused.log" PULL_KEYS="$TMP/pull-authorized_keys" "$TMP/pull-bin/ssh" shifter-pull@server "$@" < "$TMP/pull-key.pub"
  failed
  said '^pull-serve: '
}

refused rm -rf "$SERVE/backups"
refused sh -c "touch $SERVE/backups/written"
refused night "../../docker"
refused night "$YESTERDAY;" rm -rf "$SERVE/backups"
refused "night \$(touch $TMP/pull-serve-ran)"
refused night '*'
refused scp -t "$SERVE/backups/$YESTERDAY"
refused rsync --server -logDtpre.iLsfxC --remove-source-files . "$SERVE/backups/"
refused nights extra
refused

served_state > "$TMP/served.after"
cmp -s "$TMP/served.before" "$TMP/served.after" || die "the server's files changed: $(diff "$TMP/served.before" "$TMP/served.after")"
[ ! -e "$TMP/pull-serve-ran" ] || die "a command in the request was run"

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

step "dumps with nowhere to go are a reminder told every day: once, then not again that day"

settings </dev/null
watch
passed
said 'watch: 0 problem\(s\), 1 reminder\(s\)'
reported '^~ offsite: not configured — every dump is on the disk it is a backup of, and no release will go out'
verdict
failed
said 'the server has something to report'
not_said 'offsite'
verdict
passed
watch
verdict
passed
[ "$(cat "$STACK/status/watch.told-week")" = "$(date -u +%G-%V) $(days_ago 0)" ] || die "the reminder was not told for today: $(cat "$STACK/status/watch.told-week")"

step "and the next day it is told again"

days_ago 1 > "$STACK/status/watch.told-week"
verdict
failed
said 'the server has something to report'
verdict
passed

step "a bare yes in OFFSITE_NOT_NEEDED is no reason, and changes nothing"

settings <<'EOF'
OFFSITE_NOT_NEEDED='yes'
EOF
watch
reported '^~ offsite: not configured — .*OFFSITE_NOT_NEEDED in \.backup\.env is not a reason'
[ "$(cat "$STACK/status/watch.remind-period")" = day ] || die "a bare yes made the reminder weekly"

step "a daily reminder put right the same day leaves the weekly one beside it already told"

settings <<'EOF2'
OFFSITE_NOT_NEEDED='a test stand; its database is thrown away'
EOF2
watch
passed
reported '^~ offsite: not configured; \.backup\.env says it is not needed here'
[ "$(cat "$STACK/status/watch.remind-period")" = week ] || die "the reminders did not turn weekly"
verdict
passed
said 'watch: nothing new to report'

step "a box that says why it needs no copy is reminded weekly, like anything else that is due"

settings <<'EOF'
OFFSITE_NOT_NEEDED='a test stand; its database is thrown away'
EOF
forget_watch
watch
passed
reported '^~ offsite: not configured; \.backup\.env says it is not needed here: a test stand; its database is thrown away$'
not_reported 'no release will go out'
verdict
failed
verdict
passed
[ "$(cat "$STACK/status/watch.told-week")" = "$(date -u +%G-%V)" ] || die "the reminder was not told for this week: $(cat "$STACK/status/watch.told-week")"
backup
passed
said 'offsite: \.backup\.env says it is not needed here: a test stand'
status_is offsite unset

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

step "a container with no healthcheck of its own is looked at like the others"

# The proxy and the migration have none. Docker 29 reads the inspect template
# against the container's raw JSON, where a missing Health is a missing key
# and an error rather than an empty field, and the whole stack went unread.
BARE=host-check-bare-$$
compose run -T --no-deps --name "$BARE" proxy true </dev/null >/dev/null 2>&1 || die "the container without a healthcheck could not be run"
watch
not_reported '^! docker:'
not_reported '^! containers:'
docker rm -f "$BARE" >/dev/null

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

# Where the pings land. Started again further down, for the cases that come
# after the ones that stop it to see a ping go undelivered.
start_pings() {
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
}

start_pings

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

step "the pull from outside pings too: bare when it passed, with its summary when it failed"

: > "$TMP/pings"
pull --ping "$PING/pull"
passed
pinged '^GET /pull$'
served "$TODAY" cut
pull --ping "$PING/pull/"
failed
pinged '^POST /pull/fail$'
pinged "  \\| pull-backup FAIL: the night $TODAY is not whole"
rm -rf "${SERVE:?}/backups/$TODAY"
: > "$TMP/pings"
ln -s "$$" "$PULLED/.pull.lock"
pull --ping "$PING/pull"
[ "$CODE" -eq 75 ] || die "it exited $CODE, and should have exited 75"
pinged '^POST /pull/fail$'
pinged '  \| pull-backup FAIL: another run .* is still going in '
rm -f "$PULLED/.pull.lock"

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

# ==== Keys for the deploy user ====

# The part of bootstrap.sh that writes them, run as it is but with the files
# here and chown only seen being called: it needs no root for anything else.
part 'Keys for the deploy user' 'Firewall' > "$TMP/bootstrap-keys.sh"
[ -s "$TMP/bootstrap-keys.sh" ] || die "bootstrap.sh no longer has the headings this reads it by"
mkdir -p "$TMP/keys-bin"
cat > "$TMP/keys-bin/chown" <<EOF2
#!/bin/sh
echo "\$*" >> "$TMP/chown.calls"
EOF2
chmod +x "$TMP/keys-bin/chown"

deploy_keys() {
  LOG=$TMP/bootstrap-keys.log
  CODE=0
  env -i PATH="$TMP/keys-bin:$PATH" DEPLOY_USER=deploy ROOT_KEYS="$TMP/root-keys" DEPLOY_KEYS="$TMP/deploy-keys" \
    bash -euo pipefail "$TMP/bootstrap-keys.sh" > "$LOG" 2>&1 || CODE=$?
  sed 's/^/   /' "$LOG"
}

step "the first bootstrap gives the deploy user root's keys, for its eyes only"

ssh-keygen -q -t ed25519 -N '' -C root-key -f "$TMP/root-key"
ssh-keygen -q -t ed25519 -N '' -C check-key -f "$TMP/check-key"
cp "$TMP/root-key.pub" "$TMP/root-keys"
rm -f "$TMP/deploy-keys" "$TMP/chown.calls"
deploy_keys
passed
cmp -s "$TMP/deploy-keys" "$TMP/root-keys" || die "the deploy user's keys are not root's"
[ "$(mode_of "$TMP/deploy-keys")" = 600 ] || die "the deploy user's keys are $(mode_of "$TMP/deploy-keys")"
grep -qx "deploy:deploy $TMP/deploy-keys" "$TMP/chown.calls" || die "the keys were not given to the deploy user: $(cat "$TMP/chown.calls")"

step "a second bootstrap keeps a key given to the deploy user since, and adds root's only once"

# The key given since, as an editor may leave it: no newline at the end.
printf '%s' "$(cat "$TMP/check-key.pub")" >> "$TMP/deploy-keys"
deploy_keys
passed
grep -qxF "$(cat "$TMP/check-key.pub")" "$TMP/deploy-keys" || die "the key given since is gone: $(cat "$TMP/deploy-keys")"
[ "$(grep -cxF "$(cat "$TMP/root-key.pub")" "$TMP/deploy-keys")" = 1 ] || die "root's key is not there exactly once: $(cat "$TMP/deploy-keys")"
[ "$(wc -l < "$TMP/deploy-keys" | tr -d ' ')" = 2 ] || die "the file is not two keys, one to a line: $(cat "$TMP/deploy-keys")"
said 'добавлено 0, всего 2'

step "and a key root gets later is added beside both"

cp "$TMP/deploy-keys" "$TMP/deploy-keys.before"
deploy_keys
passed
cmp -s "$TMP/deploy-keys" "$TMP/deploy-keys.before" || die "a run with nothing new changed the file"
ssh-keygen -q -t ed25519 -N '' -C later-key -f "$TMP/later-key"
cat "$TMP/later-key.pub" >> "$TMP/root-keys"
deploy_keys
passed
said 'добавлено 1, всего 3'
grep -qxF "$(cat "$TMP/check-key.pub")" "$TMP/deploy-keys" || die "the key given since is gone"
grep -qxF "$(cat "$TMP/later-key.pub")" "$TMP/deploy-keys" || die "root's later key was not added"

# ==== A release ====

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
# Each call is written down, with any offsite password it was handed.
cat > "$TMP/release-bin/docker" <<EOF
#!/bin/bash
echo "\$* \${RESTIC_PASSWORD:+RESTIC_PASSWORD=\$RESTIC_PASSWORD}" >> "$TMP/docker.calls"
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

release() {
  rm -f "$TMP/docker.calls" "$STACK/.env.release" "$STACK/.env.release.next"
  cp "$TMP/crontab" "$TMP/crontab.before"
  HOME="$TMP/home" PATH="$TMP/release-bin:$PATH" as_cron "$TMP/release.log" bash "$STACK/docker/release.sh" 0123456789abcdef0123456789abcdef01234567
}

# refused_release <what the log says> — and nothing on the box was touched.
refused_release() {
  release
  [ "$CODE" -eq 78 ] || die "it exited $CODE, and should have refused with 78"
  said "$1"
  said 'refusing to release 0123456789abcdef0123456789abcdef01234567: the release running on this box, its crontab and its images are as they were'
  [ ! -e "$TMP/docker.calls" ] || die "docker was called: $(cat "$TMP/docker.calls")"
  [ ! -e "$STACK/.env.release" ] && [ ! -e "$STACK/.env.release.next" ] || die "the release was written down"
  cmp -s "$TMP/crontab" "$TMP/crontab.before" || die "the crontab was rewritten"
}

step "a release onto a box whose dumps never leave it stops before it changes anything, and says what to write"

settings </dev/null
refused_release '^offsite: not configured — the nightly dumps would never leave this box'
said "RESTIC_REPOSITORY, RESTIC_PASSWORD, AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY"
said "OFFSITE_NOT_NEEDED='"

step "and so does one with no .backup.env at all"

rm -f "$STACK/.backup.env"
refused_release '^offsite: not configured'

step "a bare yes is not a reason"

settings <<'EOF'
OFFSITE_NOT_NEEDED='1'
EOF
refused_release "OFFSITE_NOT_NEEDED in .* says '1', which is not a reason"

step "a restic repository without its password is not a copy"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
EOF
refused_release 'RESTIC_REPOSITORY is set in .* and RESTIC_PASSWORD is not'

step "nor are settings that cannot be read"

printf "%s\nOFFSITE_CMD='unfinished\n" "$QUIET" > "$STACK/.backup.env"
refused_release 'could not be read as shell'

step "a box that says why it needs no copy is released onto, with a warning in the release's log"

settings <<'EOF'
OFFSITE_NOT_NEEDED='a test stand; its database is thrown away'
EOF
release
passed
said '^WARNING offsite: not configured, and .*\.backup\.env says it is not needed here: a test stand; its database is thrown away$'
said 'healthy: 0123456789abcdef0123456789abcdef01234567'

step "with an offsite copy configured a release goes out without a warning, and the copy's password stays out of docker's environment"

settings <<EOF
RESTIC_REPOSITORY='$TMP/bucket'
RESTIC_PASSWORD='host-check'
EOF
release
passed
said '^offsite: restic, '
not_said 'WARNING'
[ -s "$TMP/docker.calls" ] || die "docker was never called"
! grep -q RESTIC_PASSWORD "$TMP/docker.calls" || die "docker was run with the offsite password in its environment"

step "a release puts four lines in the crontab, once each, for scripts that shipped, and leaves other lines alone"

settings <<'EOF'
OFFSITE_CMD='true'
EOF

for _ in first second; do
  release
  passed
  said '^offsite: OFFSITE_CMD$'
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

step "with PULL_RELEASE=on a release adds the line for docker/pull-release.sh, once; switched off, the next release takes it out"

settings <<'EOF'
OFFSITE_CMD='true'
PULL_RELEASE='on'
EOF

for _ in first second; do
  release
  passed
done

[ "$(grep -c '# shifter-pull-release$' "$TMP/crontab")" = 1 ] || die "the crontab does not have exactly one line for shifter-pull-release: $(cat "$TMP/crontab")"
grep -q -x '\*/5 \* \* \* \* /opt/shifter/docker/pull-release.sh >> /opt/shifter/backups/pull-release.log 2>&1 # shifter-pull-release' "$TMP/crontab" \
  || die "the line for docker/pull-release.sh is not the one expected: $(grep shifter-pull-release "$TMP/crontab")"
[ -x "$STACK/docker/pull-release.sh" ] || die "the crontab runs docker/pull-release.sh, which did not ship or cannot be run"
[ "$(wc -l < "$TMP/crontab" | tr -d ' ')" = 7 ] || die "the crontab has $(wc -l < "$TMP/crontab" | tr -d ' ') lines, not seven: $(cat "$TMP/crontab")"

settings <<'EOF'
OFFSITE_CMD='true'
PULL_RELEASE='off'
EOF
release
passed
! grep -q shifter-pull-release "$TMP/crontab" || die "the line for docker/pull-release.sh stayed with PULL_RELEASE off"
[ "$(wc -l < "$TMP/crontab" | tr -d ' ')" = 6 ] || die "the crontab has $(wc -l < "$TMP/crontab" | tr -d ' ') lines, not six: $(cat "$TMP/crontab")"

# ==== A release the box fetches itself ====

# docker/pull-release.sh against a stack of its own, with a curl that answers
# for GitHub, the registry and codeload out of files here. The commits it
# fetches carry a make-room.sh and a release.sh that only write down how they
# were called, and whether the release lock was held when they were.
PULL=$TMP/pull
PSTACK=$TMP/pull-stack
mkdir -p "$PULL/src" "$TMP/pull-bin"

OLD=1111111111111111111111111111111111111111
NEW=2222222222222222222222222222222222222222
BAD=3333333333333333333333333333333333333333
UNMARKED=4444444444444444444444444444444444444444
ROOMLESS=5555555555555555555555555555555555555555

cat > "$TMP/pull-bin/curl" <<'EOF'
#!/bin/bash
# The URL and the options pull-release.sh gives; everything else is ignored.
out=-
write=
url=
while [ $# -gt 0 ]; do
  case $1 in
    -o) out=$2; shift ;;
    -w) write=$2; shift ;;
    -m | -H) shift ;;
    https://*) url=$1 ;;
  esac
  shift
done

echo "$url" >> "@PULL@/curl.calls"

# @PULL@/down holds a pattern: every address that matches it is unreachable.
if [ -f "@PULL@/down" ] && [[ $url == $(cat "@PULL@/down") ]]; then
  exit 6
fi

body() {
  if [ "$out" = - ]; then cat; else cat > "$out"; fi
}

case $url in
  'https://api.github.com/repos/4booser/Shifter/actions/workflows/deploy.yml/runs?branch=main&status=success&per_page=1')
    body < "@PULL@/runs.json"
    ;;
  'https://api.github.com/repos/4booser/Shifter/actions/workflows/deploy.yml/runs?head_sha='*'&status=success&per_page=1')
    sha=${url#*head_sha=}
    sha=${sha%%&*}
    number=$(awk -v sha="$sha" '$1 == sha { print $2 }' "@PULL@/run-numbers")
    if [ -n "$number" ]; then
      printf '{\n  "total_count": 1,\n  "workflow_runs": [\n    {\n      "head_sha": "%s",\n      "run_number": %s\n    }\n  ]\n}\n' "$sha" "$number" | body
    else
      printf '{\n  "total_count": 0,\n  "workflow_runs": [\n\n  ]\n}\n' | body
    fi
    ;;
  'https://ghcr.io/token?scope=repository:4booser/'*)
    echo '{"token":"anonymous"}' | body
    ;;
  https://ghcr.io/v2/4booser/*/manifests/*)
    rest=${url#https://ghcr.io/v2/4booser/}
    if grep -q -x "${rest%%/*}:${rest##*/}" "@PULL@/tags"; then code=200; else code=404; fi
    [ -z "$write" ] || printf '%s' "$code"
    ;;
  https://codeload.github.com/4booser/Shifter/tar.gz/*)
    [ -f "@PULL@/${url##*/}.tar.gz" ] || exit 22
    body < "@PULL@/${url##*/}.tar.gz"
    ;;
  *)
    exit 7
    ;;
esac
EOF
sed -i.bak "s|@PULL@|$PULL|g" "$TMP/pull-bin/curl" && rm -f "$TMP/pull-bin/curl.bak"
chmod +x "$TMP/pull-bin/curl"

# How a fetched script tells whether the release lock is held, and on fd 9,
# where release.sh looks for it: fd 9 open, and the lock taken as flock sees
# it where there is a real one rather than a stand-in.
LOCKED='if ! { true >&9; } 2>/dev/null; then echo free
elif [ -e "'"$TMP"'/release-bin/flock" ]; then echo held
elif flock -n "$STACK/.release.lock" true; then echo free
else echo held; fi'

# commit <sha> <status release.sh exits with> [<status make-room.sh exits
# with>] — the archive codeload serves.
commit() {
  local dir="$PULL/src/Shifter-$1"

  mkdir -p "$dir/docker"
  cp "$ROOT/compose.prod.yaml" "$dir/"
  cp "$ROOT"/docker/* "$dir/docker/"
  echo "# $1" >> "$dir/compose.prod.yaml"

  cat > "$dir/docker/make-room.sh" <<EOF
#!/bin/bash
echo "make-room IMAGES=\$IMAGES \$($LOCKED)" >> "$PULL/calls"
exit "${3:-0}"
EOF
  cat > "$dir/docker/release.sh" <<EOF
#!/bin/bash
echo "release \$1 \$($LOCKED) \$(pwd)" >> "$PULL/calls"
# Written before the wait for healthy, as the real one does, and so there
# whether or not it then fails.
printf 'REGISTRY=%s\nTAG=%s\n' "\$IMAGES" "\$1" > .env.release
exit "$2"
EOF
  tar -czf "$PULL/$1.tar.gz" -C "$PULL/src" "Shifter-$1"
}

commit "$NEW" 0
commit "$BAD" 1
commit "$UNMARKED" 0
commit "$ROOMLESS" 0 1

# newest <sha> — what GitHub says the last successful Deploy run on main was,
# in its own layout. Each commit has its run, numbered in the order pushed.
run_of() {
  case $1 in
    "$OLD") echo 10 ;;
    "$BAD") echo 11 ;;
    "$NEW") echo 12 ;;
    "$UNMARKED") echo 13 ;;
    *) echo 14 ;;
  esac
}

for sha in "$OLD" "$BAD" "$NEW" "$UNMARKED" "$ROOMLESS"; do
  echo "$sha $(run_of "$sha")"
done > "$PULL/run-numbers"

newest() {
  cat > "$PULL/runs.json" <<EOF
{
  "total_count": 1,
  "workflow_runs": [
    {
      "id": 1,
      "name": "Deploy",
      "head_branch": "main",
      "head_sha": "$1",
      "run_number": $(run_of "$1"),
      "pull_requests": [
        {
          "number": 1,
          "head": { "sha": "0000000000000000000000000000000000000000" }
        }
      ]
    }
  ]
}
EOF
}

# Every commit but the unmarked one passed its checks.
for sha in "$OLD" "$NEW" "$BAD" "$ROOMLESS"; do
  printf 'shifter:%s\nshifter:checked-%s\nshifter-migrate:%s\nshifter-migrate:checked-%s\n' "$sha" "$sha" "$sha" "$sha"
done > "$PULL/tags"
printf 'shifter:%s\nshifter-migrate:%s\n' "$UNMARKED" "$UNMARKED" >> "$PULL/tags"

# The watch's pings are asserted below, and the server that takes them was
# stopped above to see one go undelivered.
start_pings

# A box running OLD, with the scripts of this checkout, that fetches its own.
pull_stack() {
  rm -rf "$PSTACK"
  mkdir -p "$PSTACK/backups"
  cp "$ROOT/compose.prod.yaml" "$PSTACK/"
  cp -R "$ROOT/docker" "$PSTACK/docker"
  chmod +x "$PSTACK"/docker/*.sh
  printf 'REGISTRY=ghcr.io/4booser\nTAG=%s\n' "$OLD" > "$PSTACK/.env.release"
  cat > "$PSTACK/.backup.env" <<EOF
$QUIET
OFFSITE_NOT_NEEDED='a test stand; its database is thrown away'
PULL_RELEASE='on'
WATCH_PING_URL='$PING/watch'
EOF
  chmod 600 "$PSTACK/.backup.env"
  # Past its first run, which only learns the run of what is running.
  mkdir -p "$PSTACK/status"
  echo "$(run_of "$OLD") $OLD" > "$PSTACK/status/pull-release.run"
  rm -f "$PULL/down"
}

pull_release() {
  : > "$PULL/calls"
  : > "$PULL/curl.calls"
  as_cron "$PSTACK/backups/pull-release.log" env STACK="$PSTACK" PATH="$TMP/pull-bin:$TMP/release-bin:$PATH" \
    "$PSTACK/docker/pull-release.sh"
}

pull_watch() {
  as_cron "$PSTACK/backups/watch.log" env STACK="$PSTACK" PATH="$TMP/release-bin:$PATH" "$PSTACK/docker/watch.sh"
}

pull_reported() { grep -E -q -- "$1" "$PSTACK/status/watch.report" || die "nothing in the watch's report matches: $1 — $(cat "$PSTACK/status/watch.report")"; }
pull_not_reported() { ! grep -E -q -- "$1" "$PSTACK/status/watch.report" || die "the watch's report has a line matching: $1"; }

# What a release would change: the stack's files and the release it names.
stack_state() {
  (cd "$PSTACK" && find compose.prod.yaml docker .env.release -type f -exec cksum {} + | sort && { find .incoming -mindepth 1 2>/dev/null || true; } | sort)
}

unchanged() {
  stack_state > "$TMP/stack.after"
  cmp -s "$TMP/stack.before" "$TMP/stack.after" || die "the stack changed: $(diff "$TMP/stack.before" "$TMP/stack.after")"
  [ ! -s "$PULL/calls" ] || die "a release was started: $(cat "$PULL/calls")"
}

fetched() { grep -q "$1" "$PULL/curl.calls" || die "nothing was asked of $1: $(cat "$PULL/curl.calls")"; }
not_fetched() { ! grep -q "$1" "$PULL/curl.calls" || die "$1 was asked: $(cat "$PULL/curl.calls")"; }

step "a box with .pull-paused asks nothing and changes nothing, and says so once"

pull_stack
newest "$NEW"
touch "$PSTACK/.pull-paused"
stack_state > "$TMP/stack.before"
pull_release
passed
said 'pull-release: paused'
[ ! -s "$PULL/curl.calls" ] || die "a paused box asked: $(cat "$PULL/curl.calls")"
unchanged
pull_release
passed
[ ! -s "$LOG" ] || die "a paused box said so again the same day"
unchanged

step "the commit that is running already is not fetched again, and is said at most once a day"

pull_stack
newest "$OLD"
stack_state > "$TMP/stack.before"
pull_release
passed
said "nothing new; $OLD is running"
[ "$(grep -c '^https://api.github.com/' "$PULL/curl.calls")" = 1 ] || die "GitHub was asked other than once: $(cat "$PULL/curl.calls")"
not_fetched codeload
unchanged
pull_release
passed
[ ! -s "$LOG" ] || die "a run with nothing new wrote to the log again the same day"

step "a commit whose images are not marked checked- is not released, and not asked about again"

pull_stack
newest "$UNMARKED"
stack_state > "$TMP/stack.before"
pull_release
failed
said "$UNMARKED failed: ghcr.io/4booser/shifter has no checked-$UNMARKED"
not_fetched codeload
unchanged
grep -q "^$UNMARKED " "$PSTACK/.pull-release.failed" || die "the refusal was not written down: $(cat "$PSTACK/.pull-release.failed" 2>/dev/null)"
pull_release
passed
not_fetched ghcr.io
unchanged

step "a release that fails is written down, is not tried again, and the watch tells of it"

pull_stack
newest "$BAD"
pull_release
failed
grep -q "^release $BAD " "$PULL/calls" || die "release.sh was not run: $(cat "$PULL/calls")"
said "$BAD failed: docker/release.sh exited 1"
grep -q "^$BAD [0-9]* [^ ]* docker/release.sh exited 1\$" "$PSTACK/.pull-release.failed" \
  || die "the failure was not written down with its sha and time: $(cat "$PSTACK/.pull-release.failed" 2>/dev/null)"
[ ! -e "$PSTACK/.incoming/pull-$BAD" ] || die "the waiting room was left behind"

# release.sh failed after it wrote .env.release, as one that never got
# healthy does: the commit is named there, and is still a failure.
grep -q -x "TAG=$BAD" "$PSTACK/.env.release" || die "the fake release.sh did not name $BAD in .env.release"
stack_state > "$TMP/stack.before"
pull_release
passed
not_fetched codeload
unchanged
[ -e "$PSTACK/.pull-release.failed" ] || die "the failure went with the commit named in .env.release"

: > "$TMP/pings"
pull_watch
passed
pull_reported "^! pull-release: the release of $BAD failed at "
grep -q '^POST /watch/fail$' "$TMP/pings" || die "the watch did not ping a failure: $(cat "$TMP/pings")"
grep -q "pull-release: the release of $BAD failed" "$TMP/pings" || die "the failure ping did not say what failed: $(cat "$TMP/pings")"

step "a newer commit that passed is fetched and released under the lock, and the failure before it is cleared"

newest "$NEW"
pull_release
passed
fetched "codeload.github.com/4booser/Shifter/tar.gz/$NEW"
[ "$(grep -c '^https://api.github.com/' "$PULL/curl.calls")" = 1 ] || die "GitHub was asked other than once: $(cat "$PULL/curl.calls")"
printf 'make-room IMAGES=ghcr.io/4booser held\nrelease %s held %s\n' "$NEW" "$PSTACK" > "$TMP/calls.expected"
cmp -s "$PULL/calls" "$TMP/calls.expected" || die "not make-room.sh and then release.sh $NEW, each under the lock: $(cat "$PULL/calls")"
grep -q -x "# $NEW" "$PSTACK/compose.prod.yaml" || die "the commit's compose.prod.yaml is not in the stack"
cmp -s "$PSTACK/docker/release.sh" "$PULL/src/Shifter-$NEW/docker/release.sh" || die "the commit's docker/ is not in the stack"
[ ! -e "$PSTACK/.pull-release.failed" ] || die "the failure before it is still on record"
[ ! -e "$PSTACK/.incoming/pull-$NEW" ] || die "the waiting room was left behind"
said "pull-release: $NEW is live \\(was $BAD\\)"

pull_watch
pull_not_reported '^! pull-release:'

step "a run older than the one whose commit runs here is not released over it"

# NEW went out above as run 12. Its run being re-run, the last successful one
# is OLD's, run 10.
newest "$OLD"
stack_state > "$TMP/stack.before"
pull_release
passed
said "the last successful run, 10 for $OLD, is older than run 12"
not_fetched codeload
unchanged

step "the first run on a box learns the run of the commit running there and releases nothing; an older run is then not released over it"

pull_stack
rm -f "$PSTACK/status/pull-release.run"
printf 'REGISTRY=ghcr.io/4booser\nTAG=%s\n' "$NEW" > "$PSTACK/.env.release"
# The API answering from behind: the newest successful run it names is older
# than the one that shipped what runs here.
newest "$OLD"
stack_state > "$TMP/stack.before"
pull_release
passed
said "$NEW runs here, from Deploy run 12"
[ "$(grep -c '^https://api.github.com/' "$PULL/curl.calls")" = 1 ] || die "GitHub was asked other than once: $(cat "$PULL/curl.calls")"
fetched "head_sha=$NEW"
unchanged
pull_release
passed
said "the last successful run, 10 for $OLD, is older than run 12"
not_fetched codeload
unchanged

step "a failed commit released by hand since is running, and the failure on record goes"

pull_stack
newest "$BAD"
echo "$BAD 1 2026-01-01T00:00:00Z docker/release.sh exited 1" > "$PSTACK/.pull-release.failed"
aged 1 "$PSTACK/.pull-release.failed"
printf 'REGISTRY=ghcr.io/4booser\nTAG=%s\n' "$BAD" > "$PSTACK/.env.release"
pull_release
passed
not_fetched codeload
[ ! -s "$PULL/calls" ] || die "a release was started: $(cat "$PULL/calls")"
[ ! -e "$PSTACK/.pull-release.failed" ] || die "the failure stayed on record after the commit was released by hand"

step "a box whose make-room.sh refuses keeps the release it runs, files and all, and the refusal is written down"

pull_stack
newest "$ROOMLESS"
stack_state > "$TMP/stack.before"
pull_release
failed
said "$ROOMLESS failed: docker/make-room.sh exited 1"
grep -q '^make-room ' "$PULL/calls" || die "make-room.sh was not run: $(cat "$PULL/calls")"
: > "$PULL/calls"
unchanged
grep -q "^$ROOMLESS " "$PSTACK/.pull-release.failed" || die "the refusal was not written down"

step "with PULL_RELEASE not on, nothing is asked and nothing changes, from the first run after it is switched off"

pull_stack
newest "$NEW"
sed -i.bak "s/^PULL_RELEASE=.*/PULL_RELEASE='off'/" "$PSTACK/.backup.env" && rm -f "$PSTACK/.backup.env.bak"
stack_state > "$TMP/stack.before"
pull_release
passed
[ ! -s "$PULL/curl.calls" ] || die "a box with PULL_RELEASE off asked: $(cat "$PULL/curl.calls")"
unchanged

step "a box with no release on it yet says the first one is by hand"

pull_stack
newest "$NEW"
rm -f "$PSTACK/.env.release"
pull_release
[ "$CODE" -eq 78 ] || die "it exited $CODE, not 78"
said 'names no release; the first one onto this box is by hand'
[ ! -s "$PULL/calls" ] || die "a release was started: $(cat "$PULL/calls")"

if [ ! -e "$TMP/release-bin/flock" ]; then
  step "a pause that comes while it waits for the release lock is kept"

  pull_stack
  newest "$NEW"
  stack_state > "$TMP/stack.before"
  : > "$TMP/release-held"
  # shellcheck disable=SC2016  # the "$1" is the inner shell's
  flock "$PSTACK/.release.lock" sh -c 'while [ -e "$1" ]; do sleep 0.2; done' held "$TMP/release-held" &
  HOLDER=$!
  # shellcheck disable=SC2016
  sh -c 'sleep 3; touch "$1"; rm -f "$2"' pause "$PSTACK/.pull-paused" "$TMP/release-held" &
  PAUSER=$!
  sleep 1
  pull_release
  wait "$PAUSER" "$HOLDER" 2>/dev/null || true
  passed
  said 'paused by .* while this waited for the release lock'
  unchanged
fi

step "with GitHub, the registry or codeload out of reach, nothing on the box is changed and the run fails with one line"

for down in '*' 'https://ghcr.io/*' 'https://codeload.github.com/*'; do
  pull_stack
  newest "$NEW"
  echo "$down" > "$PULL/down"
  stack_state > "$TMP/stack.before"
  pull_release
  failed
  [ "$(wc -l < "$LOG" | tr -d ' ')" = 1 ] || die "with $down out of reach the log has other than one line"
  said 'nothing on this box was changed'
  unchanged
  [ ! -e "$PSTACK/.pull-release.failed" ] || die "with $down out of reach the release was written down as failed"
done

step "a commit that passed an hour ago and is not running here is a problem for the watch"

pull_stack
mkdir -p "$PSTACK/status"
echo "$NEW $(( $(date +%s) - 7200 ))" > "$PSTACK/status/pull-release.candidate"
pull_watch
pull_reported "^! pull-release: $NEW passed its checks 1[0-9]{2} minutes ago and this box still runs $OLD"

echo "$NEW $(( $(date +%s) - 600 ))" > "$PSTACK/status/pull-release.candidate"
pull_watch
pull_not_reported '^! pull-release:'

step "GitHub silent for an hour is a problem, a pause a reminder, and a PULL_RELEASE that is neither on nor off a problem in the settings"

aged 2 "$PSTACK/status/pull-release.candidate"
pull_watch
pull_reported '^! pull-release: GitHub last told it what to release 1[0-9]{2} minutes ago'

touch "$PSTACK/.pull-paused"
pull_watch
pull_reported '^~ pull-release: paused since '
pull_not_reported '^! pull-release:'
rm -f "$PSTACK/.pull-paused"

sed -i.bak "s/^PULL_RELEASE=.*/PULL_RELEASE='yes'/" "$PSTACK/.backup.env" && rm -f "$PSTACK/.backup.env.bak"
pull_watch
pull_reported "^! settings: PULL_RELEASE is 'yes'; only on switches it on"

printf '\nEvery case held.\n'
