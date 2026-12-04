#!/bin/bash
# Nightly dumps of both databases, run from the deploy user's crontab; the
# line is written there by docker/release.sh on every release.
#
# Each night gets its own gzipped pair; a night older than 14 days goes.
# The dumps are verified by gzip integrity, by pg_dump's closing line and by
# a non-empty table count — a backup that was never checked is a hope, not a
# backup — and take their names only once they have passed.
#
# Then the pair is sent off the machine, when $STACK/.backup.env says where
# to (docker/backup.env.example lists what that takes). Every run writes
# which of the three it was: "offsite ok", "offsite FAIL" or "offsite: not
# configured". A run that only says "backup ok" cannot be told from one whose
# dumps never left the disk they are a backup of.
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=docker/lib.sh
. "$HERE/lib.sh"

KEEP_DAYS=14
STAMP=$(date +%F)
DIR="$BACKUPS/$STAMP"

# Set by the last line. An exit from anywhere else is a failure, whatever its
# code says: a settings file that calls exit must not pass for a backup.
DONE=0
REASON=

finish() {
  local code=$?

  trap - EXIT
  rm -f "$DIR"/*.sql.gz.part
  # A night with nothing in it is not left looking like a night.
  rmdir "$DIR" 2>/dev/null || true

  if [ "$code" -eq 0 ] && [ "$DONE" -eq 1 ]; then
    record backup ok "$DIR"
    notify "${BACKUP_PING_URL:-}" ok || say "the ping could not be delivered"
  else
    [ "$code" -ne 0 ] || code=1
    say "backup FAIL (exit $code)${REASON:+: $REASON}"
    record backup FAIL "${REASON:-exit $code}"
    notify "${BACKUP_PING_URL:-}" fail || say "the failure ping could not be delivered"
  fi

  exit "$code"
}

trap finish EXIT

# Read first, so that a run which gets no further than this still knows whom
# to tell.
load_config

mkdir -p "$DIR"
log_to "$BACKUPS/backup.log"

tables=0

for db in shifter tokens; do
  # Written beside its final name and moved there only once both dumps have
  # passed. A dump pg_dump did not finish must never sit where the restore
  # drill, or a person in a hurry, would take it for last night's.
  part="$DIR/$db.sql.gz.part"

  if ! compose exec -T db pg_dump -U shifter_user --no-owner "$db" </dev/null | gzip > "$part"; then
    REASON="pg_dump of $db did not finish"
    exit 1
  fi

  if ! gzip -t < "$part"; then
    REASON="the $db dump is not a readable gzip archive"
    exit 1
  fi

  if ! dump_complete "$part"; then
    REASON="the $db dump is cut short: pg_dump's closing line is missing"
    exit 1
  fi

  # The dump must actually contain the schema it claims to. A complete dump
  # of a database that has just been created, or is half way through being
  # restored, passes everything above.
  if [ "$db" = shifter ]; then
    tables=$(gzip -dc < "$part" | grep -c '^CREATE TABLE' || true)

    if [ "$tables" -lt 5 ]; then
      REASON="backup sanity failed: only $tables tables in shifter dump"
      exit 1
    fi
  fi

done

# Both or neither. A second run on the same date that got shifter and then
# failed on tokens used to leave tonight's shifter beside yesterday's tokens:
# two valid dumps from different moments, which the drill would pass and a
# restore would load as one population. Each dump waits under .part until the
# other has passed too, and only then do both take their names.
for db in shifter tokens; do
  mv "$DIR/$db.sql.gz.part" "$DIR/$db.sql.gz"
done

# Only what this and the drill made: the nights, named for their dates, and
# a drill's working directory left by one that was killed. Anything else in
# here is somebody's own copy, and theirs to remove.
find "$BACKUPS" -mindepth 1 -maxdepth 1 -type d \
  \( -name '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' -o -name '.drill.*' \) \
  -mtime +"$KEEP_DAYS" -exec rm -rf {} +

# Off the machine. With OFFSITE_CMD it is a command of the owner's own, run
# by bash with the night's directory as "$1": a whole command line, so it may
# quote, pipe and name the directory wherever it needs it. It used to be
# word-split and given the directory as one more word, which a pipe or a
# quoted argument did not survive. Otherwise, with a restic repository named,
# it is offsite.sh.
offsite() {
  local mode status=0

  if [ -n "$CONFIG_ERROR" ]; then
    say "offsite FAIL: $CONFIG_ERROR"
    record offsite FAIL "the settings could not be read"
    REASON="the dumps are made, the offsite copy is not"
    return 1
  fi

  mode=$(offsite_mode)

  case $mode in
    none)
      say "offsite: not configured — these dumps exist only on this disk (see docker/backup.env.example)"

      if grep -q '^OFFSITE_CMD=.' "$STACK/.env" 2>/dev/null; then
        say "offsite: OFFSITE_CMD is set in .env, which only docker compose reads; it belongs in .backup.env"
      fi

      record offsite unset "not configured"
      return 0
      ;;

    command)
      bash -c "$OFFSITE_CMD" offsite "$DIR" </dev/null || status=$?
      ;;

    restic)
      bash "$HERE/offsite.sh" push "$DIR" || status=$?
      ;;
  esac

  if [ "$status" -ne 0 ]; then
    say "offsite FAIL ($mode, exit $status): tonight's dumps are on this disk only"
    record offsite FAIL "$mode, exit $status"
    REASON="the dumps are made, the offsite copy is not"
    return 1
  fi

  say "offsite ok"
  record offsite ok "$mode"
}

offsite

say "backup ok: $DIR ($tables tables)"
DONE=1
