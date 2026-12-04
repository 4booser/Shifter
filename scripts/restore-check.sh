#!/usr/bin/env bash
# Does docker/restore.sh do what it says, and nothing when it should do
# nothing?
#
#   scripts/restore-check.sh
#   PG_BIN=/opt/homebrew/opt/postgresql@17/bin PORT=5372 scripts/restore-check.sh
#
# restore.sh is run once, in anger, on a box where a mistake costs people
# their data, and without this its first real run would also be its first
# run. Docker is not needed and nothing outside a temporary directory is
# touched: initdb makes a cluster there on $PORT, and a `docker` placed
# earlier on PATH answers the few `docker compose` calls the script makes by
# running the same commands against that cluster. The script under test is
# not told any of this — it runs exactly the lines it runs on the server.
#
# Each case puts the two databases into a known state, runs the script, and
# holds the exit status, the last line and the databases themselves against
# what should have happened. "Unchanged" means the same databases by oid with
# the same contents by checksum, not merely the same row counts.
#
# Needs initdb, pg_ctl, psql and pg_dump of one Postgres version: on PATH, or
# in PG_BIN. KEEP=1 leaves the directory behind for a look.
set -euo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
PORT=${PORT:-55432}

if [ -z "${PG_BIN:-}" ]; then
  PG_BIN=$(dirname "$(command -v initdb || echo /nowhere/initdb)")
fi
for tool in initdb pg_ctl psql pg_dump pg_isready postgres; do
  if [ ! -x "$PG_BIN/$tool" ]; then
    echo "no $tool in '$PG_BIN': put Postgres on PATH or set PG_BIN" >&2
    exit 2
  fi
done

T=$(mktemp -d "${TMPDIR:-/tmp}/restore-check.XXXXXX")
STACK="$T/stack"
STATE="$T/state"
FAILURES=0
CASES=0

cleanup() {
  "$PG_BIN/pg_ctl" -D "$T/data" -m immediate stop >/dev/null 2>&1 || true
  if [ "${KEEP:-}" = 1 ]; then
    echo "kept: $T"
  else
    rm -rf "$T"
  fi
}
trap cleanup EXIT

# ==== A cluster shaped like the one in the container ====

# shifter_user as superuser and trust for local connections, which is what the
# postgres image gives the stack. No socket: its path has a length limit that
# a temporary directory on macOS is already past.
"$PG_BIN/initdb" -D "$T/data" -U shifter_user --auth=trust -E UTF8 --locale=C >/dev/null
cat >>"$T/data/postgresql.conf" <<EOF
port = $PORT
listen_addresses = '127.0.0.1'
unix_socket_directories = ''
fsync = off
EOF
"$PG_BIN/pg_ctl" -D "$T/data" -l "$T/postgres.log" -w start >/dev/null

q() {
  PGOPTIONS="-c client_min_messages=warning" \
    "$PG_BIN/psql" -X -q -v ON_ERROR_STOP=1 -h 127.0.0.1 -p "$PORT" -U shifter_user "$@"
}

dump() {
  "$PG_BIN/pg_dump" -h 127.0.0.1 -p "$PORT" -U shifter_user --no-owner "$@"
}

# ==== Stand-ins for what a Mac does not have ====

mkdir -p "$T/bin" "$STACK" "$STATE"
cat >"$T/bin/docker" <<'EOF'
#!/usr/bin/env bash
# Only the `docker compose` calls restore.sh makes, answered by a local
# Postgres. $SHIM_STATE/running lists the services that are "up".
set -euo pipefail
printf '%s\n' "$*" >>"$SHIM_STATE/docker.log"
[ "${1:-}" = compose ] || { echo "stand-in: only 'docker compose'" >&2; exit 125; }
shift
file=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    -f) file=$2; shift 2 ;;
    --env-file)
      [ -f "$2" ] || { echo "couldn't find env file: $2" >&2; exit 1; }
      shift 2
      ;;
    *) break ;;
  esac
done
[ -f "$file" ] || { echo "stand-in: no compose file '$file'" >&2; exit 1; }
sub=${1:-}
shift || true
running="$SHIM_STATE/running"
touch "$running"
case "$sub" in
  ps)
    [ "${1:-}" = --format ] || { echo "stand-in: unexpected ps $*" >&2; exit 125; }
    [ "${SHIM_FAIL:-}" != ps ] || { echo "Cannot connect to the Docker daemon" >&2; exit 1; }
    while IFS= read -r service; do
      [ -z "$service" ] || echo "$service Up 5 minutes (healthy)"
    done <"$running"
    ;;
  stop)
    # What a request still being served does to the database on its way out.
    if [ -n "${SHIM_LAST_WRITE:-}" ]; then
      "$SHIM_PGBIN/psql" -X -q -h 127.0.0.1 -p "$SHIM_PGPORT" -U shifter_user -d shifter -c "$SHIM_LAST_WRITE"
    fi
    for service in "$@"; do
      grep -vx "$service" "$running" >"$running.next" || true
      mv "$running.next" "$running"
    done
    ;;
  up)
    [ "$*" = "-d db" ] || { echo "stand-in: unexpected up $*" >&2; exit 125; }
    grep -qx db "$running" || echo db >>"$running"
    ;;
  exec)
    [ "${1:-}" = -T ] && [ "${2:-}" = db ] || { echo "stand-in: unexpected exec $*" >&2; exit 125; }
    shift 2
    grep -qx db "$running" || { echo 'service "db" is not running' >&2; exit 1; }
    if [ -f "$SHIM_STATE/swapped" ]; then
      case " $* " in
        *" -d shifter "*) echo "stand-in: shifter does not answer since the swap" >&2; exit 1 ;;
      esac
    fi
    [ ! -f "$SHIM_STATE/gone" ] || { echo "stand-in: the database is gone" >&2; exit 1; }
    command=$1
    shift
    [ "${SHIM_FAIL:-}" != "$command" ] || { echo "$command: stand-in told to fail" >&2; exit 1; }
    case " $* " in
      *" --single-transaction "*)
        if [ "${SHIM_PAUSE:-}" = load ]; then
          touch "$SHIM_STATE/paused"
          sleep 3
        fi
        ;;
      *" -d postgres -q -f - "*)
        # The one call shaped like this is the swap.
        case "${SHIM_AT_SWAP:-}" in
          refuse)
            echo "stand-in: the swap never reached the server" >&2
            exit 1
            ;;
          vanish)
            touch "$SHIM_STATE/gone"
            echo "stand-in: the database went away" >&2
            exit 1
            ;;
          check-fails)
            touch "$SHIM_STATE/swapped"
            ;;
          lose-the-answer)
            PGHOST=127.0.0.1 PGPORT=$SHIM_PGPORT "$SHIM_PGBIN/$command" "$@"
            echo "stand-in: the connection dropped after COMMIT" >&2
            exit 1
            ;;
        esac
        ;;
    esac
    PGHOST=127.0.0.1 PGPORT=$SHIM_PGPORT exec "$SHIM_PGBIN/$command" "$@"
    ;;
  *)
    echo "stand-in: unsupported 'docker compose $sub'" >&2
    exit 125
    ;;
esac
EOF
# util-linux flock is not on a Mac; the lock is only ever busy when a case
# says so.
cat >"$T/bin/flock" <<'EOF'
#!/bin/sh
[ ! -f "$SHIM_STATE/lock-busy" ]
EOF
# Somebody else's stack cannot be made without root, so the question "who am
# I" is the half that gets a different answer.
cat >"$T/bin/id" <<'EOF'
#!/bin/sh
if [ -n "${SHIM_WHOAMI:-}" ] && [ "$*" = "-un" ]; then
  echo "$SHIM_WHOAMI"
  exit 0
fi
exec /usr/bin/id "$@"
EOF
chmod +x "$T/bin/docker" "$T/bin/flock" "$T/bin/id"

mkdir -p "$STACK/docker"
cp "$ROOT/compose.prod.yaml" "$STACK/"
cp "$ROOT/docker/init-databases.sh" "$STACK/docker/"
printf 'SHIFTER_JWT_KEY=check-only-key-thirty-two-characters\nPOSTGRES_PASSWORD=check\n' >"$STACK/.env"

# ==== What the dumps are taken from ====

# The tables restore.sh names, with the things a restore gets wrong when it
# goes wrong quietly: foreign keys, identity sequences, an empty table, and a
# value that looks like the end of a COPY block and the start of the next.
q -d postgres -c "CREATE DATABASE src_shifter" -c "CREATE DATABASE src_tokens" \
  -c "CREATE DATABASE src_others" -c "CREATE DATABASE src_others_tokens" \
  -c "CREATE DATABASE src_migrated" -c "CREATE DATABASE src_migrated_tokens"
SCHEMA=$(cat <<'SQL'
CREATE TABLE "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL PRIMARY KEY,
    "ProductVersion" character varying(32) NOT NULL);
CREATE TABLE "Users" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "Login" text NOT NULL UNIQUE,
    "About" text);
CREATE TABLE "Locations" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "UserId" integer NOT NULL REFERENCES "Users" ON DELETE CASCADE,
    "Name" text NOT NULL);
CREATE TABLE "Shifts" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "UserId" integer NOT NULL REFERENCES "Users" ON DELETE CASCADE,
    "Name" text NOT NULL);
CREATE TABLE "Days" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "UserId" integer NOT NULL REFERENCES "Users" ON DELETE CASCADE,
    "Date" date NOT NULL,
    UNIQUE ("UserId", "Date"));
CREATE TABLE "DayShifts" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "DayId" integer NOT NULL REFERENCES "Days" ON DELETE CASCADE,
    "ShiftId" integer NOT NULL REFERENCES "Shifts");
CREATE TABLE "Payouts" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "UserId" integer NOT NULL REFERENCES "Users" ON DELETE CASCADE);
INSERT INTO "__EFMigrationsHistory" VALUES
    ('20260811141541_Shifter', '10.0.0'), ('20261102152700_TeamRoster', '10.0.0');
SQL
)
TOKENS_SCHEMA=$(cat <<'SQL'
CREATE TABLE "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL PRIMARY KEY,
    "ProductVersion" character varying(32) NOT NULL);
CREATE TABLE "Tokens" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "UserId" integer NOT NULL,
    "Token" text NOT NULL UNIQUE);
INSERT INTO "__EFMigrationsHistory" VALUES ('20260811141620_Tokens', '10.0.0');
SQL
)

q -d src_shifter -c "$SCHEMA" -f - <<'SQL'
INSERT INTO "Users" ("Login", "About") VALUES
    ('anna', NULL),
    ('boris', E'line one\n\\.\nCOPY public."Users" ("Id") FROM stdin;\nlast\ttabbed'),
    ('vira', 'три смены');
INSERT INTO "Locations" ("UserId", "Name") SELECT "Id", 'Бар' FROM "Users";
INSERT INTO "Shifts" ("UserId", "Name") SELECT "Id", 'Вечер' FROM "Users";
INSERT INTO "Days" ("UserId", "Date") SELECT "Id", DATE '2026-12-01' + g FROM "Users", generate_series(0, 4) g;
INSERT INTO "DayShifts" ("DayId", "ShiftId") SELECT d."Id", s."Id" FROM "Days" d JOIN "Shifts" s ON s."UserId" = d."UserId";
SQL
q -d src_tokens -c "$TOKENS_SCHEMA" \
  -c "INSERT INTO \"Tokens\" (\"UserId\", \"Token\") SELECT g % 3 + 1, md5(g::text) FROM generate_series(1, 4) g"

# The other population: people who signed up on the new box before anything
# was restored. Their ids overlap the ones in the dump, which is the point.
q -d src_others -c "$SCHEMA" \
  -c "INSERT INTO \"Users\" (\"Login\") VALUES ('newcomer-one'), ('newcomer-two')" \
  -c "INSERT INTO \"Days\" (\"UserId\", \"Date\") SELECT \"Id\", DATE '2026-12-03' FROM \"Users\""
q -d src_others_tokens -c "$TOKENS_SCHEMA" \
  -c "INSERT INTO \"Tokens\" (\"UserId\", \"Token\") VALUES (1, 'newcomer-session')"

# What a first release leaves behind: every table, rows only in the ledger.
q -d src_migrated -c "$SCHEMA"
q -d src_migrated_tokens -c "$TOKENS_SCHEMA"

GOOD="$T/dumps/good"
mkdir -p "$GOOD"
dump src_shifter | gzip >"$GOOD/shifter.sql.gz"
dump src_tokens | gzip >"$GOOD/tokens.sql.gz"

# variant <name>: a copy of the good pair to spoil.
variant() {
  mkdir -p "$T/dumps/$1"
  cp "$GOOD/shifter.sql.gz" "$GOOD/tokens.sql.gz" "$T/dumps/$1/"
  echo "$T/dumps/$1"
}

# before_trailer <directory> <sql>: the dump with one more statement in it,
# placed before pg_dump's closing lines so the file still ends as a whole one.
before_trailer() {
  gzip -dc "$1/shifter.sql.gz" \
    | awk -v extra="$2" '$0 == "-- PostgreSQL database dump complete" { print extra; print ""; print "--" } { print }' \
    | gzip >"$1/shifter.sql.gz.next"
  mv "$1/shifter.sql.gz.next" "$1/shifter.sql.gz"
}

# ==== The state of the box before a case ====

# target none | empty | migrated | people
#   empty     both databases as the image creates them, nothing inside
#   migrated  a first release has run and nobody has signed up
#   people    somebody has registered here already
target() {
  local db
  rm -f "$STATE/gone" "$STATE/paused" "$STATE/lock-busy" "$STATE/docker.log" "$STATE/swapped"
  for db in shifter tokens shifter_restore_new tokens_restore_new shifter_restore_old tokens_restore_old; do
    q -d postgres -c "DROP DATABASE IF EXISTS $db WITH (FORCE)"
  done
  rm -rf "$STACK/before-restore" "$STACK/restore.log" "$STACK/.env.release" "$STACK/.release.lock"
  case "$1" in
    none) ;;
    empty)
      q -d postgres -c "CREATE DATABASE shifter" -c "CREATE DATABASE tokens"
      ;;
    migrated)
      q -d postgres -c "CREATE DATABASE shifter TEMPLATE src_migrated" -c "CREATE DATABASE tokens TEMPLATE src_migrated_tokens"
      ;;
    people)
      q -d postgres -c "CREATE DATABASE shifter TEMPLATE src_others" -c "CREATE DATABASE tokens TEMPLATE src_others_tokens"
      ;;
  esac
}

# up <service>…: which containers the stand-in reports as running.
up() {
  : >"$STATE/running"
  local service
  for service in "$@"; do echo "$service" >>"$STATE/running"; done
}

# The \restrict lines carry a random token, new in every dump.
contents() {
  dump "$1" | grep -v -e '^\\restrict ' -e '^\\unrestrict ' | cksum
}

# Which databases there are under the names that matter, and what is in them.
databases() {
  local db
  q -d postgres -tAc "SELECT datname, oid FROM pg_database WHERE datname IN ('shifter', 'tokens') OR datname LIKE '%\\_restore\\_%' ORDER BY 1"
  for db in shifter tokens; do
    if [ "$(q -d postgres -tAc "SELECT count(*) FROM pg_database WHERE datname = '$db'")" = 1 ]; then
      contents "$db"
    fi
  done
}

# ==== Running a case and judging it ====

CODE=0
WERE=""
WAS_UP=""
NOTES=""

remember() {
  WERE=$(databases)
  WAS_UP=$(cat "$STATE/running")
}

under_test() {
  STACK="$STACK" SHIM_STATE="$STATE" SHIM_PGBIN="$PG_BIN" SHIM_PGPORT="$PORT" \
    PATH="$T/bin:$PATH" bash "$ROOT/docker/restore.sh" "$@"
}

restore() {
  remember
  set +e
  under_test "$@" >"$T/out" 2>&1 </dev/null
  CODE=$?
  set -e
}

# interrupted <signal> <script|group> <arguments…>: the same run, sent a signal
# while the first dump is on its way in. "group" is what a terminal going away
# does: the script and everything it is waiting for get it together.
interrupted() {
  local signal=$1 whom=$2 pid tries=0
  shift 2
  remember
  rm -f "$STATE/paused"
  # Job control gives the run a process group of its own to signal, and exec
  # makes the pid the script's own rather than a subshell's around it.
  set -m
  (
    export STACK SHIM_STATE="$STATE" SHIM_PGBIN="$PG_BIN" SHIM_PGPORT="$PORT" SHIM_PAUSE="load"
    PATH="$T/bin:$PATH" exec bash "$ROOT/docker/restore.sh" "$@"
  ) >"$T/out" 2>&1 </dev/null &
  pid=$!
  set +m
  while [ ! -f "$STATE/paused" ] && [ "$tries" -lt 150 ]; do
    sleep 0.1
    tries=$((tries + 1))
  done
  if [ "$whom" = group ]; then
    kill "-$signal" -- "-$pid"
  else
    kill "-$signal" "$pid"
  fi
  set +e
  wait "$pid"
  CODE=$?
  set -e
}

begin() {
  CASES=$((CASES + 1))
  NOTES=""
  printf '%s' "· $1"
}

# expect <what should hold> <command…>
expect() {
  local what=$1
  shift
  if ! "$@" >/dev/null 2>&1; then NOTES="$NOTES    not true: $what"$'\n'; fi
}

end() {
  if [ -z "$NOTES" ]; then
    echo " — ok"
    return 0
  fi
  FAILURES=$((FAILURES + 1))
  echo " — FAILED"
  printf '%s' "$NOTES"
  echo "    exit status $CODE; the script said:"
  sed 's/^/      | /' "$T/out"
}

status() { [ "$CODE" = "$1" ]; }
verdict() { tail -n 1 "$T/out" | grep -Eq "^ИТОГ: $1"; }
says() { grep -Fq -- "$1" "$T/out"; }
silent_about() { ! grep -Fq -- "$1" "$T/out"; }
same_databases() { [ "$WERE" = "$(databases)" ]; }
unchanged() { same_databases && [ "$WAS_UP" = "$(cat "$STATE/running")" ]; }
rows() { [ "$(q -d "$1" -tAc "SELECT count(*) FROM \"$2\"")" = "$3" ]; }
same_as() { [ "$(contents "$1")" = "$(contents "$2")" ]; }
tables() { [ "$(q -d "$1" -tAc "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'")" = "$2" ]; }
no_scratch() { [ "$(q -d postgres -tAc "SELECT count(*) FROM pg_database WHERE datname LIKE '%\\_restore\\_%'")" = 0 ]; }
is_up() { grep -qx "$1" "$STATE/running"; }
is_down() { ! grep -qx "$1" "$STATE/running"; }
nothing_saved() { [ ! -e "$STACK/before-restore" ]; }
login_exists() { [ "$(q -d shifter -tAc "SELECT count(*) FROM \"Users\" WHERE \"Login\" = '$1'")" = 1 ]; }
saved() { find "$STACK/before-restore" -mindepth 1 -maxdepth 1 -type d 2>/dev/null | head -n 1; }
in_saved() { gzip -dc "$(saved)/$1.sql.gz" | grep -q -- "$2"; }
logged() { grep -q -- "$1" "$STACK/restore.log"; }

echo "restore.sh against $("$PG_BIN/postgres" --version) on port $PORT"

# ==== A whole dump ====

begin "a whole dump, a new box: both databases empty, nothing running"
target empty
up
restore "$GOOD"
expect "exit 0" status 0
expect "the last line says restored" verdict "ВОССТАНОВЛЕНО из "
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "tokens is the database that was dumped" same_as tokens src_tokens
expect "no scratch database left" no_scratch
expect "the database container was started" is_up db
expect "the application was not started" is_down shifter
expect "nothing was saved, there being nothing to save" nothing_saved
expect "the log has the verdict" logged "ИТОГ: ВОССТАНОВЛЕНО"
q -d shifter -c "INSERT INTO \"Users\" (\"Login\") VALUES ('after-restore')"
expect "the identity sequence carried on from the dump" rows shifter Users 4
end

begin "a whole dump over the schema a first release migrated in, the site up"
target migrated
printf 'REGISTRY=ghcr.io/example\nTAG=0000000000000000000000000000000000000000\n' >"$STACK/.env.release"
up db shifter proxy
restore "$GOOD"
expect "exit 0 without --overwrite: there were no rows" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "tokens is the database that was dumped" same_as tokens src_tokens
expect "the application was stopped" is_down shifter
expect "and nothing else was" is_up proxy
expect "nothing was saved" nothing_saved
expect "no scratch database left" no_scratch
expect "the release's env file was passed along once there was one" grep -q -- "--env-file $STACK/.env.release" "$STATE/docker.log"
end

begin "a whole dump, no databases at all yet"
target none
up db
restore "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "tokens is the database that was dumped" same_as tokens src_tokens
end

# Avatars live in the database, so a dump has lines this long, and the awk
# that reads it is whichever one the box happens to have.
begin "a row several megabytes long, as an avatar is"
D=$(variant wide)
q -d postgres -c "DROP DATABASE IF EXISTS src_wide" -c "CREATE DATABASE src_wide TEMPLATE src_shifter"
q -d src_wide -c "INSERT INTO \"Users\" (\"Login\", \"About\") VALUES ('wide', repeat('0123456789abcdef', 250000))"
dump src_wide | gzip >"$D/shifter.sql.gz"
target empty
up db
restore "$D"
expect "exit 0" status 0
expect "it counted the long row" says "Users: в дампе 4, залито 4"
expect "shifter is the database that was dumped" same_as shifter src_wide
end

# ==== Dumps that are not whole ====

begin "the archive cut short, as a copy that died half way leaves it"
D=$(variant cut-archive)
head -c "$(($(wc -c <"$GOOD/shifter.sql.gz") / 2))" "$GOOD/shifter.sql.gz" >"$D/shifter.sql.gz"
target migrated
up db shifter
restore "$D"
expect "exit 3" status 3
expect "the last line says not restored" verdict "НЕ ВОССТАНОВЛЕНО"
expect "nothing changed, the site still up" unchanged
end

begin "a valid archive of a dump cut at a row boundary, as pg_dump dying leaves it"
D=$(variant cut-rows)
gzip -dc "$GOOD/shifter.sql.gz" | awk '{ print } /^2\tboris\t/ { exit }' | gzip >"$D/shifter.sql.gz"
q -d postgres -c "DROP DATABASE IF EXISTS naive" -c "CREATE DATABASE naive"
# The reason the check exists: psql takes this file without a murmur.
NAIVE=0
gzip -dc "$D/shifter.sql.gz" | q -d naive --single-transaction -f - >/dev/null 2>&1 || NAIVE=$?
target migrated
up db shifter
restore "$D"
expect "gzip finds nothing wrong with it" gzip -t "$D/shifter.sql.gz"
expect "psql alone, in one transaction, loads it and reports success" [ "$NAIVE" = 0 ]
expect "…leaving two users out of three" rows naive Users 2
expect "exit 3" status 3
expect "it says where the dump stops" says "обрывается раньше конца"
expect "nothing changed, the site still up" unchanged
end
q -d postgres -c "DROP DATABASE IF EXISTS naive"

begin "the tokens dump cut short"
D=$(variant cut-tokens)
gzip -dc "$GOOD/tokens.sql.gz" | head -n 40 | gzip >"$D/tokens.sql.gz"
target empty
up db
restore "$D"
expect "exit 3" status 3
expect "it says sessions can be done without" says "--without-tokens"
expect "nothing changed" unchanged
end

begin "the tokens dump missing"
D=$(variant no-tokens)
rm "$D/tokens.sql.gz"
target empty
up db
restore "$D"
expect "exit 3" status 3
expect "it says sessions can be done without" says "--without-tokens"
expect "nothing changed" unchanged
end

begin "a dump of a database nobody had registered in"
D=$(variant nobody)
dump src_migrated | gzip >"$D/shifter.sql.gz"
target migrated
up db
restore "$D"
expect "exit 3" status 3
expect "it says the dump is of an empty database" says "дамп пустой базы"
expect "nothing changed" unchanged
end

begin "the two files under each other's names"
D=$(variant swapped)
cp "$GOOD/shifter.sql.gz" "$D/tokens.sql.gz"
cp "$GOOD/tokens.sql.gz" "$D/shifter.sql.gz"
target empty
up db
restore "$D"
expect "exit 3" status 3
expect "nothing changed" unchanged
end

begin "a custom-format dump under the plain one's name"
D=$(variant custom)
dump -Fc src_shifter | gzip >"$D/shifter.sql.gz"
target empty
up db
restore "$D"
expect "exit 3" status 3
expect "it says which format it wants" says "custom-формате"
expect "nothing changed" unchanged
end

begin "a dump from a Postgres newer than the server"
D=$(variant newer)
gzip -dc "$GOOD/shifter.sql.gz" | sed 's/^-- Dumped from database version .*/-- Dumped from database version 99.1/' | gzip >"$D/shifter.sql.gz"
target empty
up db
restore "$D"
expect "exit 3" status 3
expect "nothing changed" unchanged
end

# ==== Dumps that are whole and still wrong ====

begin "a statement in the dump fails"
D=$(variant failing)
before_trailer "$D" 'SELECT 1 / 0;'
target migrated
printf 'REGISTRY=ghcr.io/example\nTAG=0000000000000000000000000000000000000000\n' >"$STACK/.env.release"
up db shifter
restore "$D"
expect "exit 1" status 1
expect "the server's own words are shown" says "division by zero"
expect "the databases are the ones that were there" same_databases
expect "no scratch database left" no_scratch
expect "the application was stopped, and the way back is printed" says "--env-file .env --env-file .env.release start shifter"
end

begin "…and the same command with a good dump straight after"
restore "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "a dump that loads without an error and does not add up"
D=$(variant short)
before_trailer "$D" 'DELETE FROM public."Days" WHERE "UserId" = 2;'
target migrated
up db
restore "$D"
expect "exit 1" status 1
expect "it says the counts differ" says "сверка не сошлась"
expect "it names the table" says "public.Days: в дампе 15, в базе 10"
expect "nothing changed" unchanged
expect "no scratch database left" no_scratch
end

# What the server quotes back beside an error is a row of somebody's data.
begin "a dump whose own constraint fails on a row, and what is said about it"
D=$(variant duplicate)
gzip -dc "$GOOD/shifter.sql.gz" | sed 's/^2\tboris\t/2\tanna\t/' | gzip >"$D/shifter.sql.gz"
target migrated
up db
restore "$D"
expect "exit 1" status 1
expect "the server's own words are shown" says "could not create unique index"
expect "…without the value that clashed" silent_about "=(anna)"
expect "…which is shown as left out" says "=(…)"
expect "nothing changed" unchanged
expect "no scratch database left" no_scratch
end

begin "a row a constraint turns down, and what is said about it"
D=$(variant failing-row)
before_trailer "$D" 'INSERT INTO public."Locations" ("UserId", "Name") VALUES (NULL, '"'secret-place'"');'
target migrated
up db
restore "$D"
expect "exit 1" status 1
expect "the server's own words are shown" says "violates not-null constraint"
expect "…without the row" silent_about "secret-place"
expect "…which is shown as left out" says "Failing row contains (…)"
expect "nothing changed" unchanged
end

begin "a value a column's type refuses, and what is said about it"
D=$(variant bad-value)
gzip -dc "$GOOD/shifter.sql.gz" | sed 's/^1\tanna\t/x-secret\tanna\t/' | gzip >"$D/shifter.sql.gz"
target migrated
up db
restore "$D"
expect "exit 1" status 1
expect "the server's own words are shown" says "invalid input syntax for type integer"
expect "…without the value" silent_about "x-secret"
expect "…and the line of the dump is named" says "COPY Users, line 1"
expect "nothing changed" unchanged
end

# ==== A box that already holds rows ====

begin "rows already there, no flag"
target people
up db shifter
restore "$GOOD"
expect "exit 2" status 2
expect "the last line says refused" verdict "ОТКАЗ"
expect "it shows what is in the way" says "public.Users — 2"
expect "nothing changed, the site still up" unchanged
expect "nothing was saved" nothing_saved
end

begin "rows already there, --overwrite"
target people
up db shifter
restore --overwrite "$GOOD"
SAVED=$(saved)
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "tokens is the database that was dumped" same_as tokens src_tokens
expect "the application was stopped" is_down shifter
expect "what was there is saved as a whole archive" gzip -t "$SAVED/shifter.sql.gz"
expect "…with the people who were there in it" in_saved shifter newcomer-two
expect "…and their sessions" in_saved tokens newcomer-session
expect "it warns that their access tokens outlive them" says "SHIFTER_JWT_KEY"
expect "no scratch database left" no_scratch
end

begin "…and the saved copy put back by the same script"
restore --overwrite "$SAVED"
expect "exit 0" status 0
expect "shifter is what was there before" same_as shifter src_others
expect "tokens is what was there before" same_as tokens src_others_tokens
end

begin "the copy of what is about to be overwritten cannot be taken"
target people
up db shifter
SHIM_FAIL="pg_dump" restore --overwrite "$GOOD"
expect "exit 1" status 1
expect "no half-written copy is left looking like a backup" [ -z "$(find "$STACK/before-restore" -name '*.sql.gz*' 2>/dev/null)" ]
expect "the people who were there are still there" login_exists newcomer-two
expect "the databases are the ones that were there" same_databases
expect "no scratch database left" no_scratch
end

begin "sessions without people: the site ran once and nobody is registered now"
target migrated
q -d tokens -c "INSERT INTO \"Tokens\" (\"UserId\", \"Token\") VALUES (9, 'stale')"
up db
restore "$GOOD"
expect "exit 2: a session is a row" status 2
expect "it says there are no people in it" says "людей в этой базе нет"
expect "nothing changed" unchanged
end

begin "…and --overwrite over that"
restore --overwrite "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "the stale session is in the saved copy" in_saved tokens stale
expect "it does not offer to put an empty site back" silent_about "Вернуть его"
end

begin "somebody registers while the application is being stopped, no flag"
target migrated
up db shifter
SHIM_LAST_WRITE="INSERT INTO \"Users\" (\"Login\") VALUES ('latecomer')" restore "$GOOD"
expect "exit 2" status 2
expect "the last line says refused" verdict "ОТКАЗ"
expect "the latecomer is still there" login_exists latecomer
expect "no scratch database left" no_scratch
expect "the application was stopped, and the way back is printed" says "start shifter"
end

begin "somebody registers while the application is being stopped, --overwrite"
target migrated
up db shifter
SHIM_LAST_WRITE="INSERT INTO \"Users\" (\"Login\") VALUES ('latecomer')" restore --overwrite "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "the latecomer is in the saved copy" in_saved shifter latecomer
end

# ==== Sessions ====

begin "--without-tokens on a new box"
target empty
up db
restore --without-tokens "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "tokens is there and empty, for migrate to fill" tables tokens 0
end

begin "--without-tokens over somebody else's sessions"
target people
up db
restore --overwrite --without-tokens "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "the other population's sessions did not stay beside it" tables tokens 0
expect "…and are in the saved copy" in_saved tokens newcomer-session
end

# The tokens dump is taken after the shifter one, and somebody can sign up in
# between: a session whose owner the shifter dump never saw.
begin "a session whose owner is not in the shifter dump"
D=$(variant orphan)
q -d postgres -c "DROP DATABASE IF EXISTS src_orphan_tokens" -c "CREATE DATABASE src_orphan_tokens TEMPLATE src_tokens"
q -d src_orphan_tokens -c "INSERT INTO \"Tokens\" (\"UserId\", \"Token\") VALUES (99, 'orphan-session')"
dump src_orphan_tokens | gzip >"$D/tokens.sql.gz"
target empty
up db
restore "$D"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "the owned sessions came across" rows tokens Tokens 4
expect "the orphan did not" [ "$(q -d tokens -tAc "SELECT count(*) FROM \"Tokens\" WHERE \"Token\" = 'orphan-session'")" = 0 ]
expect "it says so" says "не переносятся"
expect "…and so does the last line" verdict "ВОССТАНОВЛЕНО.*сессий без владельца не перенесено: 1"
expect "no scratch database left" no_scratch
end

begin "a pair whose files are a day apart"
D=$(variant apart)
touch -t 202611300300 "$D/tokens.sql.gz"
target empty
up db
restore "$D"
expect "exit 0" status 0
expect "it says they look like two nights" says "с разных ночей"
end

# ==== The box itself ====

begin "a release holds the lock"
target empty
up db
touch "$STATE/lock-busy"
restore "$GOOD"
expect "exit 75" status 75
expect "nothing changed" unchanged
end

begin "docker does not answer"
target empty
up db
SHIM_FAIL="ps" restore "$GOOD"
expect "exit 1" status 1
expect "the last line says not restored" verdict "НЕ ВОССТАНОВЛЕНО"
expect "nothing changed" unchanged
end

begin "run as somebody who does not own the stack"
target empty
up db
SHIM_WHOAMI="root" restore "$GOOD"
expect "exit 1" status 1
expect "it says whose stack this is" says "принадлежит пользователю"
expect "nothing changed" unchanged
expect "no lock file was left for the owner to trip over" [ ! -e "$STACK/.release.lock" ]
end

begin "no .env in the stack directory"
target empty
up db
mv "$STACK/.env" "$STACK/.env.aside"
restore "$GOOD"
mv "$STACK/.env.aside" "$STACK/.env"
expect "exit 1" status 1
expect "nothing changed" unchanged
end

begin "the stack's docker/ directory was not brought along"
target empty
up
mv "$STACK/docker" "$STACK/docker.aside"
restore "$GOOD"
mv "$STACK/docker.aside" "$STACK/docker"
expect "exit 1" status 1
expect "it names the file the database container would have been started without" says "docker/init-databases.sh"
expect "the database container was not started" is_down db
end

begin "scratch databases left by a run that was killed"
target migrated
q -d postgres -c "CREATE DATABASE shifter_restore_new" -c "CREATE DATABASE tokens_restore_old"
q -d shifter_restore_new -c "CREATE TABLE half_loaded (x integer)"
up db
restore "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "a database renamed aside with nothing under its own name"
target none
q -d postgres -c "CREATE DATABASE shifter_restore_old TEMPLATE src_others"
up db
restore "$GOOD"
expect "exit 1" status 1
expect "it names the database it will not drop" says "ALTER DATABASE shifter_restore_old RENAME TO shifter"
expect "nothing changed" unchanged
end

begin "a swap that went through and was not tidied up after, run again"
target empty
up db
restore "$GOOD"
q -d postgres -c "CREATE DATABASE shifter_restore_old TEMPLATE src_migrated"
rm -f "$STACK/restore.log"
restore "$GOOD"
expect "exit 2" status 2
expect "it says the swap already happened" says "успел подменить базы"
expect "it lists what it found" says "временные базы прошлого запуска: shifter_restore_old"
expect "nothing changed" unchanged
end

begin "somebody's psql still connected to the database being replaced"
target migrated
up db
"$PG_BIN/psql" -X -q -h 127.0.0.1 -p "$PORT" -U shifter_user -d shifter -c "SELECT pg_sleep(60)" >/dev/null 2>&1 &
BYSTANDER=$!
sleep 1
restore "$GOOD"
wait "$BYSTANDER" 2>/dev/null || true
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "the same command twice"
target empty
up db
restore "$GOOD"
restore "$GOOD"
expect "the second run is refused" status 2
expect "it says a restore has already happened here" says "уже прошло"
expect "nothing changed" unchanged
end

# ==== Cut off in the middle ====

begin "told to stop while a dump is loading"
target migrated
up db
interrupted TERM script "$GOOD"
expect "exit 143" status 143
expect "the last line says not restored" verdict "НЕ ВОССТАНОВЛЕНО"
expect "nothing changed" unchanged
expect "no scratch database left" no_scratch
expect "the log has the verdict" logged "ИТОГ: НЕ ВОССТАНОВЛЕНО"
end

begin "the terminal goes away while a dump is loading"
target people
up db shifter
interrupted HUP group --overwrite "$GOOD"
expect "it did not exit 0" [ "$CODE" != 0 ]
expect "the last line says not restored" verdict "НЕ ВОССТАНОВЛЕНО"
expect "the databases are the ones that were there" same_databases
expect "no scratch database left" no_scratch
expect "the log has the verdict" logged "ИТОГ: НЕ ВОССТАНОВЛЕНО"
end

begin "…and the same command after logging back in"
restore --overwrite "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "whoever was reading the output stops reading"
target empty
up db
remember
set +e
under_test "$GOOD" 2>&1 </dev/null | head -n 3 >/dev/null
CODE=${PIPESTATUS[0]}
set -e
cp "$STACK/restore.log" "$T/out"
expect "the run still went to its end" status 0
expect "the log has the verdict" logged "ИТОГ: ВОССТАНОВЛЕНО"
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "the server refuses the swap"
target migrated
up db
SHIM_AT_SWAP="refuse" restore "$GOOD"
expect "exit 1" status 1
expect "the last line says not restored" verdict "НЕ ВОССТАНОВЛЕНО: подмена баз не прошла"
expect "nothing changed" unchanged
expect "no scratch database left" no_scratch
end

begin "the swap happens and the answer is lost on the way back"
target migrated
up db
SHIM_AT_SWAP="lose-the-answer" restore "$GOOD"
expect "exit 0: the server was asked, not psql believed" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

begin "the swap happens and the check after it cannot be made"
target migrated
up db
SHIM_AT_SWAP="check-fails" restore "$GOOD"
rm -f "$STATE/swapped"
expect "exit 4: replaced, not verified" status 4
expect "the last line says the swap was made" verdict "ПОДМЕНА ВЫПОЛНЕНА"
expect "it does not claim the databases are untouched" silent_about "не изменены"
expect "shifter is the database that was dumped" same_as shifter src_shifter
end

begin "…and the same command after that"
restore "$GOOD"
expect "exit 2" status 2
expect "it says a restore has already happened here" says "уже прошло"
expect "nothing changed" unchanged
end

begin "the database goes away at the moment of the swap"
target migrated
up db shifter
SHIM_AT_SWAP="vanish" restore "$GOOD"
rm -f "$STATE/gone"
expect "exit 1" status 1
expect "the last line admits it does not know" verdict "СОСТОЯНИЕ НЕИЗВЕСТНО"
expect "it does not claim the databases are untouched" silent_about "не изменены"
expect "it does not offer to start the application over them" silent_about "start shifter"
end

begin "…and the same command once the database is back"
restore "$GOOD"
expect "exit 0" status 0
expect "shifter is the database that was dumped" same_as shifter src_shifter
expect "no scratch database left" no_scratch
end

# ==== Asked wrongly ====

begin "no directory given"
target empty
up db
restore
expect "exit 64" status 64
expect "nothing changed" unchanged
end

begin "a directory that is not there"
restore "$T/dumps/no-such-night"
expect "exit 64" status 64
expect "nothing changed" unchanged
end

begin "an unknown flag"
restore --force "$GOOD"
expect "exit 64" status 64
expect "nothing changed" unchanged
end

begin "--help"
restore --help
expect "exit 0" status 0
expect "it prints the usage" says "usage:"
expect "and no verdict, having done nothing to give one on" silent_about "ИТОГ"
expect "nothing changed" unchanged
end

echo
if [ "$FAILURES" -gt 0 ]; then
  echo "$FAILURES of $CASES cases failed"
  exit 1
fi
echo "all $CASES cases passed"
