# What the host's own scripts share: backup.sh, restore-drill.sh, offsite.sh
# and watch.sh, all run by the deploy user's crontab. Sourced, never run.
#
# It exists so that the four of them read one configuration file the same
# way, write their lines the same way, and leave their results where the
# watch can find them. A backup whose failure is a line in a log nobody opens
# has not been checked by anybody.
#
# shellcheck shell=bash
# shellcheck disable=SC2034  # some of what is set here is read by the callers

STACK=${STACK:-/opt/shifter}
BACKUPS=$STACK/backups

# One short file per job, saying when it last finished and how. The watch
# reads these rather than the logs: a log has to be parsed, and a job that
# died before writing anything leaves no line to parse at all, only a file
# that has stopped getting newer.
STATUS=$STACK/status

# What this run said, kept so that a failure can be reported with its reason.
# Only the lines written by say: the output of psql or restic can quote a row
# of somebody's data, and that goes to the log on this box and nowhere else.
SAID=

say() {
  local line
  line="$(date -u +%Y-%m-%dT%H:%M:%SZ) $*"
  SAID="$SAID$line
"
  printf '%s\n' "$line"
}

# Cron sends a job's output to its log. Run by hand it would only reach the
# terminal, and the one run somebody watched would be the one with no record,
# so then it is copied to the log as well.
log_to() {
  mkdir -p "$(dirname "$1")"
  if [ -t 1 ]; then
    exec > >(tee -a "$1") 2>&1
  fi
}

# With DOCKER_LIMIT set, the call is given that many seconds and no more. The
# watch sets it: a docker that has stopped answering must not leave a check
# hanging with the next one queueing up behind it.
compose() {
  local files=(-f "$STACK/compose.prod.yaml" --env-file "$STACK/.env")
  if [ -f "$STACK/.env.release" ]; then
    files+=(--env-file "$STACK/.env.release")
  fi

  if [ -n "${DOCKER_LIMIT:-}" ]; then
    timeout "$DOCKER_LIMIT" docker compose "${files[@]}" "$@"
  else
    docker compose "${files[@]}" "$@"
  fi
}

# The settings of these scripts live in $STACK/.backup.env, which is shell and
# is sourced. Not in the stack's .env: only docker compose reads that one, its
# syntax is not shell, and for as long as the offsite command was documented
# as belonging there it never reached the script that was to run it.
#
# Everything in it is optional, so a mistake in it must not cost the night's
# dump. The file is read with the strictness off, and a file that cannot be
# read is remembered in CONFIG_ERROR for the step that needed it to report.
CONFIG_ERROR=

load_config() {
  local file="$STACK/.backup.env" name status=0 strict=$-

  if [ -f "$file" ]; then
    set +eu
    set -a
    # shellcheck disable=SC1090
    . "$file"
    status=$?
    set +a

    case $strict in *e*) set -e ;; esac
    case $strict in *u*) set -u ;; esac

    if [ "$status" -ne 0 ]; then
      CONFIG_ERROR="$file could not be read as shell (status $status)"
    fi
  fi

  # A name left empty in the file is a thing switched off, not an empty value
  # for the tool that reads it: restic given an empty password asks nobody and
  # fails in its own words.
  for name in OFFSITE_CMD RESTIC_REPOSITORY RESTIC_PASSWORD RESTIC_PASSWORD_FILE \
              AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_DEFAULT_REGION \
              B2_ACCOUNT_ID B2_ACCOUNT_KEY; do
    if [ -z "${!name:-}" ]; then
      unset "$name"
    fi
  done
}

# Whether the dumps leave this machine, and by which road.
offsite_mode() {
  if [ -n "${OFFSITE_CMD:-}" ]; then
    echo command
  elif [ -n "${RESTIC_REPOSITORY:-}" ]; then
    echo restic
  else
    echo none
  fi
}

# record <job> <ok|FAIL|...> <a few words>
record() {
  mkdir -p "$STATUS" 2>/dev/null || return 0
  printf '%s %s %s %s\n' "$(date -u +%s)" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$2" "$3" \
    > "$STATUS/$1.new" 2>/dev/null && mv "$STATUS/$1.new" "$STATUS/$1" 2>/dev/null
  return 0
}

# notify <url> <ok|fail>
#
# A ping to a dead man's switch (Healthchecks and the services that copy its
# addresses): the bare address says "ran and passed", the same address with
# /fail says "ran and failed" and carries what was said, and silence says the
# job never ran, which is the one thing a job cannot report about itself. With
# no address set this does nothing at all, which is how every one of these
# scripts ran before.
#
# The address is a secret of sorts and is never printed. Returns non-zero when
# there was an address and the ping did not get there; the job's own result
# stands either way.
notify() {
  local url=${1%/} how=$2

  [ -n "$url" ] || return 0

  if [ "$how" = fail ]; then
    printf '%s' "$SAID" | tail -n 40 \
      | curl -fsS -m 10 --retry 3 -o /dev/null --data-binary @- "$url/fail" 2>/dev/null
  else
    curl -fsS -m 10 --retry 3 -o /dev/null "$url" 2>/dev/null
  fi
}

mtime() { date -r "$1" +%s; }

# The newest night that has a finished dump in it. Only directories named
# for a date: anything else under backups/ is somebody's own copy.
newest_dump() {
  find "$BACKUPS" -mindepth 2 -maxdepth 2 -type f \
    -path '*/[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]/shifter.sql.gz' 2>/dev/null \
    | sort | tail -n 1
}

# pg_dump ends a plain dump with this line and writes it last. A dump cut
# short anywhere — a full disk, a killed container — is still perfectly good
# gzip and loads without a single error, only without the indexes and keys
# that come at the end of the file.
dump_complete() {
  [ "$(gzip -dc < "$1" 2>/dev/null | tail -n 12 \
        | grep -c '^-- PostgreSQL database dump complete')" -ge 1 ]
}
