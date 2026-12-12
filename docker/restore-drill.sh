#!/bin/bash
# Restores the newest dump into a scratch database and checks that what comes
# out is the database.
#
#   restore-drill.sh             the newest dump on this disk; weekly
#   restore-drill.sh --offsite   the newest dump in the offsite copy; monthly
#
# A backup that has never been restored is not a backup, it is a hope. The
# nightly script proves the file is well-formed gzip that pg_dump finished
# writing — which proves the file is a file. It does not prove that loading
# it produces something with anybody's shifts in it.
#
# What a PASS here means:
#   - the archive is whole and ends where pg_dump ends a dump;
#   - every statement in it ran: the first one that fails stops the load and
#     fails the drill, with psql's own words in the log;
#   - the copy has the tables, indexes and constraints the live database has;
#   - the rows came back: a table may be empty in the copy while the live one
#     is not only when the dump itself holds it empty, and never all of them
#     at once.
#
# What it deliberately does not ask is that the copy be no larger than the
# live database. Rows are deleted for good here all the time — an account, a
# place, an expired token, a batch of stale demo accounts — and a copy from
# three in the morning is then honestly ahead of the table it is compared
# with. A drill that fails for that teaches people to stop reading it.
#
# Both run from the deploy user's crontab, same as the dump itself.
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=docker/lib.sh
. "$HERE/lib.sh"

case "${1:-}" in
  '')
    MODE=local
    JOB=restore-drill
    PING=RESTORE_DRILL_PING_URL
    SCRATCH=${SCRATCH:-restore_drill}
    ;;
  --offsite)
    MODE=offsite
    JOB=restore-drill-offsite
    PING=OFFSITE_DRILL_PING_URL
    SCRATCH=${SCRATCH:-restore_drill_offsite}
    ;;
  *)
    echo "usage: $0 [--offsite]" >&2
    exit 64
    ;;
esac

# The name goes into SQL between double quotes, so it is held to what needs
# no quoting at all.
case $SCRATCH in
  '' | *[!a-z0-9_]*)
    echo "SCRATCH must be lower-case letters, digits and underscores, not '$SCRATCH'" >&2
    exit 64
    ;;
esac

MAX_AGE_DAYS=2

# DONE is set by the last line and SKIPPED where there was nothing to drill;
# an exit from anywhere else is a failure, whatever its code says.
DONE=0
SKIPPED=0
REASON=

WORK=
SOURCE=

# sql <database> <statement> — without the notices: "does not exist, skipping"
# on every drop is not something the log needs to say twice a week.
sql() {
  compose exec -T db psql -U shifter_user -d "$1" -X -q -tA -v ON_ERROR_STOP=1 \
    -c 'SET client_min_messages = warning' -c "$2" </dev/null
}

drop_scratch() {
  sql postgres "DROP DATABASE IF EXISTS \"$SCRATCH\" WITH (FORCE);" >/dev/null 2>&1 || true
}

fail() {
  REASON=$*
  say "FAIL $*"
  exit 1
}

# However this ends, the scratch database goes: a failed drill used to leave
# one behind, and a drill that died without a word left both that and no line
# in the log.
finish() {
  local code=$?

  trap - EXIT
  drop_scratch
  [ -z "$WORK" ] || rm -rf "$WORK"

  if [ "$SKIPPED" -eq 1 ]; then
    exit 0
  fi

  if [ "$code" -eq 0 ] && [ "$DONE" -eq 1 ]; then
    record "$JOB" ok "$SOURCE"
    notify "${!PING:-}" ok || say "the ping could not be delivered"
  else
    [ "$code" -ne 0 ] || code=1

    if [ -z "$REASON" ]; then
      REASON="the drill stopped before it finished (exit $code)"
      say "FAIL $REASON"
    fi

    record "$JOB" FAIL "$REASON"
    notify "${!PING:-}" fail || say "the failure ping could not be delivered"
  fi

  exit "$code"
}

trap finish EXIT

# Read first, so that a run which gets no further than this still knows whom
# to tell.
load_config

# Beside the dumps and not in /tmp, which on this box is memory: the offsite
# drill brings a night of dumps back into it.
mkdir -p "$BACKUPS"
log_to "$BACKUPS/restore-drill.log"
WORK=$(mktemp -d "$BACKUPS/.drill.XXXXXX")

# ==== Which dumps ====

if [ "$MODE" = offsite ]; then
  [ -z "$CONFIG_ERROR" ] || fail "$CONFIG_ERROR"

  case $(offsite_mode) in
    restic) ;;
    none)
      say "offsite drill skipped: no offsite copy is configured"
      record "$JOB" unset "no offsite copy is configured"
      SKIPPED=1
      exit 0
      ;;
    command)
      say "offsite drill skipped: OFFSITE_CMD is a command of the owner's own, and this can only fetch back what offsite.sh sent"
      record "$JOB" unset "OFFSITE_CMD cannot be fetched back"
      SKIPPED=1
      exit 0
      ;;
  esac

  # Fetched whole and checked by restic on the way: the drill then reads the
  # copy that left the machine, not the one that stayed.
  bash "$HERE/offsite.sh" pull "$WORK/offsite" || fail "the offsite copy could not be fetched"
  bash "$HERE/offsite.sh" check || fail "the offsite repository did not pass restic's own check"

  NEWEST=$(find "$WORK/offsite" -type f -name shifter.sql.gz | sort | tail -n 1)
  [ -n "$NEWEST" ] || fail "the newest offsite snapshot has no shifter.sql.gz in it"
else
  NEWEST=$(newest_dump)
  [ -n "$NEWEST" ] || fail "no dump to restore"
fi

FROM=$(dirname "$NEWEST")
SOURCE="$MODE dumps of $(basename "$FROM")"

say "restoring the $SOURCE"

# A dump from a machine that is on fire is worth nothing, so the drill also
# reports how old the newest one is. Anything past two days means the nightly
# job, or its upload, has been failing quietly.
AGE_DAYS=$(( ( $(date +%s) - $(mtime "$NEWEST") ) / 86400 ))

if [ "$AGE_DAYS" -gt "$MAX_AGE_DAYS" ]; then
  fail "the newest of the $MODE dumps is $AGE_DAYS days old"
fi

# ==== What a database is made of ====

# One session, three answers, each line labelled with what it is:
#   migration|<the last migration applied>
#   object|<kind> <name>          every table, index, sequence, view, constraint
#   rows|<table>|<count>|<name as pg_dump writes it>
# count(*) and not the planner's estimate: an estimate of a freshly loaded
# table is whatever autovacuum has got round to.
survey() {
  compose exec -T db psql -U shifter_user -d "$1" -X -q -tA -v ON_ERROR_STOP=1 <<'SQL'
SELECT to_regclass('public."__EFMigrationsHistory"') IS NOT NULL AS has_history \gset
\if :has_history
  SELECT 'migration|' || coalesce(max("MigrationId"), '') FROM public."__EFMigrationsHistory";
\else
  SELECT 'migration|';
\endif

SELECT 'object|'
       || CASE c.relkind
            WHEN 'r' THEN 'table'
            WHEN 'p' THEN 'table'
            WHEN 'i' THEN 'index'
            WHEN 'I' THEN 'index'
            WHEN 'S' THEN 'sequence'
            WHEN 'v' THEN 'view'
            WHEN 'm' THEN 'view'
          END
       || ' ' || c.relname
FROM pg_catalog.pg_class c
WHERE c.relnamespace = 'public'::regnamespace
  AND c.relkind IN ('r', 'p', 'i', 'I', 'S', 'v', 'm');

SELECT 'object|constraint ' || r.relname || ' ' || k.conname
FROM pg_catalog.pg_constraint k
JOIN pg_catalog.pg_class r ON r.oid = k.conrelid
WHERE k.connamespace = 'public'::regnamespace;

SELECT format('SELECT %L || count(*) || %L FROM %I.%I',
              'rows|' || table_name || '|',
              '|' || quote_ident(table_schema) || '.' || quote_ident(table_name),
              table_schema, table_name)
FROM information_schema.tables
WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
\gexec
SQL
}

count_of() { grep -c "^object|$1 " "$2" || true; }

# rows_section <dump> <table, as pg_dump writes it> — what the dump holds for
# the table: "none" when it has no rows section at all, "empty" when the
# section is there with nothing in it, "rows" otherwise. pg_dump writes a
# section for every table it saw, the empty ones included.
rows_section() {
  gzip -dc < "$1" | awk -v head="COPY $2 (" '
    found == 0 && index($0, head) == 1 { getline; found = ($0 == "\\.") ? 1 : 2 }
    END { print (found == 1 ? "empty" : found == 2 ? "rows" : "none") }'
}

# drill <database> <scratch database>
drill() {
  local db=$1 scratch=$2 file="$FROM/$1.sql.gz"
  local started live copy live_at copy_at differing empty=0 tables=0
  local in_copy=0 live_rows=0 copy_rows=0
  local verdict table was now ident

  [ -f "$file" ] || fail "$db: there is no $db.sql.gz"

  # Before a single statement is run. A cut-off archive that is still valid
  # gzip, and a dump pg_dump never finished, both load without one error and
  # give a database with no keys and no indexes in it.
  gzip -t < "$file" 2>/dev/null || fail "$db: the dump is not a readable gzip archive"
  dump_complete "$file" || fail "$db: dump truncated — pg_dump's closing line is missing"

  sql postgres "DROP DATABASE IF EXISTS \"$scratch\" WITH (FORCE);" >/dev/null \
    || fail "$db: the scratch database could not be cleared"
  sql postgres "CREATE DATABASE \"$scratch\";" >/dev/null \
    || fail "$db: the scratch database could not be created"

  # ON_ERROR_STOP, or psql prints a statement that failed, carries on and
  # exits zero: a dump that loses a table, an index or a foreign key on the
  # way in was a PASS. One transaction, so a load that stops leaves nothing
  # half-made to be counted. What psql says goes to the log, not to /dev/null.
  started=$(date +%s)

  if ! gzip -dc < "$file" \
       | compose exec -T db psql -U shifter_user -d "$scratch" -X -q \
           -v ON_ERROR_STOP=1 --single-transaction >/dev/null; then
    fail "$db: the dump would not load; what psql said is on the lines above"
  fi

  say "$db: loaded in $(( $(date +%s) - started ))s"

  live="$WORK/$db.live"
  copy="$WORK/$db.copy"

  survey "$db" > "$live" || fail "$db: the live database could not be read"
  survey "$scratch" > "$copy" || fail "$db: the restored copy could not be read"

  # ==== The same schema ====

  live_at=$(sed -n 's/^migration|//p' "$live")
  copy_at=$(sed -n 's/^migration|//p' "$copy")

  { grep '^object|' "$live" || true; } | LC_ALL=C sort > "$live.objects"
  { grep '^object|' "$copy" || true; } | LC_ALL=C sort > "$copy.objects"

  if [ -n "$live_at" ] && [ -z "$copy_at" ]; then
    # Not an older schema but another database: an empty one, or a dump made
    # with the rows left out.
    fail "$db: the dump has no migration history in it, and the live database is at $live_at"
  elif [ "$live_at" != "$copy_at" ]; then
    # A release between the dump and the drill is allowed to have changed the
    # schema. The dump's own migration history says which schema it is, and
    # it is not held to a newer one.
    say "$db: live is at ${live_at:-no migration} and the dump at ${copy_at:-no migration}; a release changed the schema since the dump, so the two are not compared object by object"
  elif ! diff "$live.objects" "$copy.objects" > "$WORK/$db.diff"; then
    sed -n 's/^< object|/in live, missing from the copy: /p; s/^> object|/in the copy, not in live: /p' \
      "$WORK/$db.diff" > "$WORK/$db.differing"
    differing=$(wc -l < "$WORK/$db.differing" | tr -d ' ')

    while IFS= read -r table; do
      say "FAIL $db: $table"
    done < <(head -n 20 "$WORK/$db.differing")

    fail "$db: the restored copy is not the schema the live database has ($differing objects differ)"
  else
    say "ok $db: $(count_of table "$copy.objects") tables, $(count_of index "$copy.objects") indexes, $(count_of constraint "$copy.objects") constraints, the same as live at ${copy_at:-no migration}"
  fi

  # ==== The rows ====

  awk -F'|' '
    $1 != "rows" { next }
    FILENAME == ARGV[1] { live[$2] = $3; next }
    { copy[$2] = $3; ident[$2] = $4 }
    END {
      for (t in copy) {
        if (!(t in live))                      print "left|" t "||" copy[t] "|"
        else if (live[t] > 0 && copy[t] == 0)  print "empty|" t "|" live[t] "|0|" ident[t]
        else                                   print "ok|" t "|" live[t] "|" copy[t] "|"
      }
      for (t in live) if (!(t in copy))        print "new|" t "|" live[t] "||"
    }' "$live" "$copy" | LC_ALL=C sort -t'|' -k2,2 > "$WORK/$db.rows"

  while IFS='|' read -r verdict table was now ident; do
    tables=$((tables + 1))

    # What the copy has, and where the rows are. The migration history is
    # left out of the second count: it has rows in a database that holds
    # nothing else.
    if [ "$verdict" != new ]; then
      in_copy=$((in_copy + 1))

      if [ "$table" != __EFMigrationsHistory ]; then
        [ "${was:-0}" -eq 0 ] || live_rows=$((live_rows + 1))
        [ "${now:-0}" -eq 0 ] || copy_rows=$((copy_rows + 1))
      fi
    fi

    case $verdict in
      ok)
        say "ok $db.$table: live $was, restored $now"
        ;;
      left)
        say "ok $db.$table: restored $now; live no longer has the table"
        ;;
      new)
        say "ok $db.$table: live $was; the table is newer than the dump"
        ;;
      empty)
        # Rows in live and none in the copy is what a lost table looks like.
        # It is also what a table looks like that got its first row after
        # three in the morning, and the dump tells the two apart.
        case $(rows_section "$file" "$ident") in
          empty)
            say "ok $db.$table: live $was, restored 0; the dump holds the table empty, so its first rows are newer than the dump"
            ;;
          rows)
            say "FAIL $db.$table: live $was, restored 0, and the dump has rows for it"
            empty=$((empty + 1))
            ;;
          *)
            say "FAIL $db.$table: live $was, restored 0, and the dump has no rows section for it"
            empty=$((empty + 1))
            ;;
        esac
        ;;
    esac
  done < "$WORK/$db.rows"

  [ "$in_copy" -gt 0 ] || fail "$db: the restored copy has no tables in it"
  [ "$empty" -eq 0 ] || fail "$db: $empty of $tables tables came back without their rows"

  # One table at a time, empty can be honest. All of them at once cannot:
  # that is a dump of an empty database, however complete, and restoring it
  # would give back a service with nobody in it.
  if [ "$live_rows" -gt 0 ] && [ "$copy_rows" -eq 0 ]; then
    fail "$db: the live database has rows in $live_rows table(s) and the restored copy has none in any; a dump of an empty database, unless every one of those rows is newer than the dump"
  fi

  say "ok $db: $tables tables counted, none lost its rows"

  sql postgres "DROP DATABASE IF EXISTS \"$scratch\" WITH (FORCE);" >/dev/null || true
}

# Refresh tokens live in this database now. A night from an older release
# may still hold a tokens.sql.gz beside it, which nothing restores any more.
drill shifter "$SCRATCH"

say "PASS restore drill ($SOURCE)"
DONE=1
