#!/bin/bash
# Fetches the server's last finished night of dumps to a machine that is not
# the server, and keeps the last few here. The second road out for the
# backups: docker/offsite.sh sends them away when the server runs it, and this
# takes them whether the server is in a state to send anything or not.
#
#   pull-backup.sh --from shifter-pull@SERVER --to DIR [options]
#   pull-backup.sh grant PUBLIC-KEY-FILE [/opt/shifter]
#
# Nothing about where it runs is written in here: everything is an option,
# or the variable beside it, so cron can be given either.
#
#   --from  PULL_FROM      user@host the server is reached as (required)
#   --to    PULL_TO        the directory the nights are kept in (required)
#   --keep  PULL_KEEP      how many nights to keep here (14)
#   --key   PULL_KEY       the private key, when it is not ssh's default
#   --port  PULL_PORT      the server's ssh port, when it is not 22
#   --max-days PULL_MAX_DAYS  the newest night on the server may be this
#                          many days old, and no older (2)
#   --max-mb PULL_MAX_MB   the most a night may weigh as it comes, in MB:
#                          a server in somebody else's hands could send
#                          without end and fill this disk (2048)
#   --ping  PULL_PING_URL  a dead man's switch: pinged bare on success, with
#                          /fail and the summary on failure
#   PULL_SSH               the ssh to use (ssh)
#
# One line of summary at the end, "pull-backup ok: …" or "pull-backup FAIL: …",
# and exit 0 only for ok: a night that could not be fetched, or was not whole,
# or too large, or a server whose newest night is too old, all fail. So does
# a run that finds another still going in the same directory, with exit 75.
#
# On the server the key can do one thing: ask docker/pull-serve.sh for the
# list of nights and for one night's dumps. "grant" prints the line for its
# authorized_keys that says so; README, «Второй путь копии», has the rest.
#
# What counts as a whole night is what docker/backup.sh checks before it
# names a dump: the archive reads, pg_dump's closing line is there, and the
# dump has the schema in it. A night is fetched aside, checked, and only then
# put where the nights are; a night that fails takes nothing away.
set -uo pipefail

# Every person's data is in these dumps: for this user's eyes only.
umask 077

usage() {
  sed -n '7,8p' "$0" | sed 's/^# //' >&2
  exit 64
}

# ==== The line for the server's authorized_keys ====

if [ "${1:-}" = grant ]; then
  [ "$#" -ge 2 ] && [ "$#" -le 3 ] || usage
  key=$(cat "$2") || exit 1
  stack=${3:-/opt/shifter}

  # One key, one line: a second line in the file would come out below with
  # nothing in front of it, and that key would get a shell.
  case $key in
    *"
"*) echo "pull-backup: $2 has more than one line; give it one public key" >&2; exit 64 ;;
    ssh-* | ecdsa-* | sk-*) ;;
    *) echo "pull-backup: $2 is not a public key" >&2; exit 64 ;;
  esac

  # The path goes inside the quotes of command=, unquoted for the shell that
  # sshd runs it with: nothing in it but what a path needs.
  [[ $stack =~ ^/[A-Za-z0-9._/-]+$ ]] || { echo "pull-backup: '$stack' is not a plain absolute path" >&2; exit 64; }

  # restrict: no shell, no forwarding, no terminal, no agent; command: this
  # one script, whatever the key's holder asks for.
  printf 'restrict,command="bash %s/docker/pull-serve.sh" %s\n' "$stack" "$key"
  exit 0
fi

# ==== Options ====

FROM=${PULL_FROM:-}
TO=${PULL_TO:-}
KEEP=${PULL_KEEP:-14}
KEY=${PULL_KEY:-}
PORT=${PULL_PORT:-}
MAX_DAYS=${PULL_MAX_DAYS:-2}
MAX_MB=${PULL_MAX_MB:-2048}
PING=${PULL_PING_URL:-}
SSH=${PULL_SSH:-ssh}

while [ "$#" -gt 0 ]; do
  [ "$#" -ge 2 ] || usage

  case $1 in
    --from) FROM=$2 ;;
    --to) TO=$2 ;;
    --keep) KEEP=$2 ;;
    --key) KEY=$2 ;;
    --port) PORT=$2 ;;
    --max-days) MAX_DAYS=$2 ;;
    --max-mb) MAX_MB=$2 ;;
    --ping) PING=$2 ;;
    *) usage ;;
  esac

  shift 2
done

[ -n "$FROM" ] && [ -n "$TO" ] || usage

for number in "$KEEP" "$MAX_DAYS" "$MAX_MB" ${PORT:+"$PORT"}; do
  case $number in
    '' | *[!0-9]*) echo "pull-backup: '$number' is not a whole number" >&2; exit 64 ;;
  esac
done

# Read in base ten: 010 is ten, not eight, and 08 is not an error.
KEEP=$(( 10#$KEEP )) MAX_DAYS=$(( 10#$MAX_DAYS )) MAX_MB=$(( 10#$MAX_MB ))

[ "$KEEP" -ge 1 ] || { echo "pull-backup: --keep must be at least 1" >&2; exit 64; }
[ "$MAX_MB" -ge 1 ] || { echo "pull-backup: --max-mb must be at least 1" >&2; exit 64; }

# ==== Saying how it ended ====

STAGE=
LOCK=

finish() {
  local code=$1 line=$2

  [ -z "$STAGE" ] || rm -rf "$STAGE" "$STAGE.tar"
  [ -z "$LOCK" ] || rm -rf "$LOCK"

  echo "$line"

  if [ -n "$PING" ]; then
    if [ "$code" -eq 0 ]; then
      curl -fsS -m 10 --retry 3 -o /dev/null "${PING%/}" 2>/dev/null
    else
      printf '%s\n' "$line" | curl -fsS -m 10 --retry 3 -o /dev/null --data-binary @- "${PING%/}/fail" 2>/dev/null
    fi || echo "pull-backup: the ping could not be delivered" >&2
  fi

  exit "$code"
}

fail() { finish 1 "pull-backup FAIL: $*"; }

trap 'fail "interrupted"' INT TERM

ask() {
  # A connection that stops moving is given up on in a minute, not left
  # holding the lock until somebody notices.
  local opts=(-o BatchMode=yes -o ConnectTimeout=20 -o ServerAliveInterval=15 -o ServerAliveCountMax=4)

  [ -z "$KEY" ] || opts+=(-i "$KEY" -o IdentitiesOnly=yes)
  [ -z "$PORT" ] || opts+=(-p "$PORT")

  # What the server says on its own stderr goes to this machine's log, and a
  # server in somebody else's hands could say it without end: the first 64 KB
  # of it, and the connection goes when it says more.
  "$SSH" "${opts[@]}" "$FROM" "$@" </dev/null 2> >(head -c 65536 >&2)
}

# The same checks docker/backup.sh makes before it names a dump.
whole() {
  gzip -t < "$1" 2>/dev/null \
    && [ "$(gzip -dc < "$1" 2>/dev/null | tail -n 12 | grep -c '^-- PostgreSQL database dump complete')" -ge 1 ]
}

# Whole days from a yyyy-mm-dd to today, UTC, without asking date(1) to parse
# one: date's options for that differ between Linux and a Mac.
days_since() {
  awk -v day="$1" -v today="$(date -u +%Y-%m-%d)" '
    function epoch_day(s,   part, y, m, d) {
      split(s, part, "-")
      y = part[1] + 0; m = part[2] + 0; d = part[3] + 0
      if (m <= 2) { y -= 1; m += 12 }
      return 365 * y + int(y / 4) - int(y / 100) + int(y / 400) + int((153 * (m - 3) + 2) / 5) + d
    }
    BEGIN { print epoch_day(today) - epoch_day(day) }'
}

# ==== One at a time ====

mkdir -p "$TO" || fail "$TO cannot be made"
TO=$(cd "$TO" && pwd)

# The lock is a symbolic link whose target is the holder's pid, because flock
# is not on a Mac: made in one step, so there is no moment when it exists and
# says nobody. One left by a run that was killed names a process that is gone,
# and is taken over.
if ! ln -s "$$" "$TO/.pull.lock" 2>/dev/null; then
  held=$(readlink "$TO/.pull.lock" 2>/dev/null)

  # Its own code, and still a summary and a ping: a run that hangs for a day
  # holds the lock through the next one, and that one is the only word of it.
  if [ -n "$held" ] && kill -0 "$held" 2>/dev/null; then
    finish 75 "pull-backup FAIL: another run ($held) is still going in $TO; nothing was fetched"
  fi

  rm -rf "$TO/.pull.lock"
  ln -s "$$" "$TO/.pull.lock" 2>/dev/null || fail "$TO/.pull.lock cannot be taken"
fi

LOCK=$TO/.pull.lock

# ==== Which night ====

# A list of nights is a few hundred bytes. One that goes on is cut off at
# 64 KB, which fails the asking rather than filling this machine's memory.
if ! listing=$(ask nights | head -c 65536); then
  fail "the server could not be asked for its nights ($FROM)"
fi

newest=$(printf '%s\n' "$listing" | awk '$2 == "complete" && $1 ~ /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$/ { n = $1 } END { print n }')
[ -n "$newest" ] || fail "the server has no finished night at all ($FROM)"

# A night from the future is a server whose clock is wrong, or one that is
# not telling the truth: kept, it would sort above every honest night here
# and push them out one by one. A day ahead is only the server's time zone.
age=$(days_since "$newest")
[ "$age" -ge -1 ] || fail "the server's newest night, $newest, is dated $(( -age )) days ahead; nothing here was changed"

# A night after the newest finished one is being written as this runs, or
# failed; either way it is not a night to keep.
skipped=$(printf '%s\n' "$listing" | awk -v n="$newest" '$2 != "complete" && $1 > n { printf "%s%s", sep, $1; sep = ", " }')
[ -z "$skipped" ] || echo "pull-backup: skipping $skipped: not finished on the server"

# ==== Fetched aside, checked, then put in place ====

STAGE=$(mktemp -d "$TO/.pull.XXXXXX") || fail "$TO cannot be written to"

# Taken up to one byte past the limit and no further: a stream that does not
# end is cut off there, and the byte past says it was more than a night.
limit=$(( MAX_MB * 1024 * 1024 ))
ask night "$newest" | head -c "$(( limit + 1 ))" > "$STAGE.tar"
fetched=("${PIPESTATUS[@]}")

if [ "$(wc -c < "$STAGE.tar" | tr -d ' ')" -gt "$limit" ]; then
  rm -f "$STAGE.tar"
  fail "the night $newest is larger than $MAX_MB MB (--max-mb); nothing here was changed"
fi

if [ "${fetched[0]}" -ne 0 ] || [ "${fetched[1]}" -ne 0 ]; then
  rm -f "$STAGE.tar"
  fail "the night $newest could not be fetched from $FROM"
fi

# Looked at before it is unpacked: a server in somebody else's hands could
# send a link or a path that climbs out of here. Plain files with a dump's
# name, and nothing else: the names one to a line, and the kind of each
# entry from the first letter of its long listing.
if ! names=$(tar -tf "$STAGE.tar" 2>/dev/null) \
   || ! kinds=$(tar -tvf "$STAGE.tar" 2>/dev/null) \
   || [ -z "$names" ] \
   || printf '%s\n' "$names" | grep -v -E -q '^[a-z_]+\.sql\.gz$' \
   || printf '%s\n' "$kinds" | grep -v -q '^-' \
   || ! tar -xf "$STAGE.tar" -C "$STAGE"; then
  rm -f "$STAGE.tar"
  fail "the night $newest came as something other than its dumps; nothing here was changed"
fi

rm -f "$STAGE.tar"

[ -f "$STAGE/shifter.sql.gz" ] || fail "the night $newest came without shifter.sql.gz"

for dump in "$STAGE"/*.sql.gz; do
  whole "$dump" || fail "the night $newest is not whole: $(basename "$dump") is cut short or not a gzip archive; nothing here was changed"
done

tables=$(gzip -dc < "$STAGE/shifter.sql.gz" | grep -c '^CREATE TABLE' || true)
[ "$tables" -ge 5 ] || fail "the night $newest has only $tables tables in its dump; nothing here was changed"

if [ -d "$TO/$newest" ]; then
  rm -rf "$TO/.replaced.$newest"
  mv "$TO/$newest" "$TO/.replaced.$newest" || fail "the copy of $newest already here cannot be moved aside"
fi

if ! mv "$STAGE" "$TO/$newest"; then
  [ ! -d "$TO/.replaced.$newest" ] || mv "$TO/.replaced.$newest" "$TO/$newest"
  fail "the night $newest cannot be put in place"
fi

STAGE=
rm -rf "$TO/.replaced.$newest"

# ==== The last few, and nothing else ====

# Only directories named for a date: anything else here is somebody's own.
# The night just fetched is kept whatever else is here, and keep-1 of the
# others beside it.
find "$TO" -mindepth 1 -maxdepth 1 -type d -name '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' \
  | grep -v -x -F "$TO/$newest" | sort \
  | awk -v keep=$(( KEEP - 1 )) '{ line[NR] = $0 } END { for (i = 1; i <= NR - keep; i++) print line[i] }' \
  | while IFS= read -r old; do rm -rf "$old"; done

kept=$(find "$TO" -mindepth 1 -maxdepth 1 -type d -name '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' | wc -l | tr -d ' ')
size=$(du -sk "$TO/$newest" | awk '{ print $1 }')

summary="night $newest from $FROM, $tables tables, ${size} KB; $kept night(s) kept in $TO"

# Fetched and whole, and still a failure: a server that stopped making dumps
# would otherwise hand over the same old night every day, and every day it
# would read as ok.
if [ "$age" -gt "$MAX_DAYS" ]; then
  fail "the newest finished night on the server is $age days old (the limit is $MAX_DAYS): $summary"
fi

finish 0 "pull-backup ok: $summary"
