# What the host's own scripts share: backup.sh, restore-drill.sh, offsite.sh,
# watch.sh and pull-release.sh, all run by the deploy user's crontab.
# Sourced, never run.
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
  for name in OFFSITE_CMD OFFSITE_NOT_NEEDED RESTIC_REPOSITORY RESTIC_PASSWORD RESTIC_PASSWORD_FILE \
              AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_DEFAULT_REGION \
              B2_ACCOUNT_ID B2_ACCOUNT_KEY; do
    if [ -z "${!name:-}" ]; then
      unset "$name"
    fi
  done
}

# Whether this box fetches its own releases (docker/pull-release.sh): only
# PULL_RELEASE=on in .backup.env says yes. Off, empty and absent are no;
# anything else is no as well, and the watch says it was not understood.
pull_release_on() {
  [ "${PULL_RELEASE:-}" = on ]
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

# Why this box may do without a copy anywhere else, in the words of
# .backup.env: OFFSITE_NOT_NEEDED, for a stand whose data nobody will ever want
# back. Prints the reason and succeeds when there is one. A bare yes is not a
# reason — whoever reads the release log a year later needs to know why — so it
# fails with 2, and with nothing written there it fails with 1.
offsite_waiver() {
  local value=${OFFSITE_NOT_NEEDED:-}

  [ -n "$value" ] || return 1

  case $(printf '%s' "$value" | tr '[:upper:]' '[:lower:]') in
    1 | y | yes | true | on) return 2 ;;
  esac

  printf '%s\n' "$value"
}

# For docker/release.sh, before it changes anything: whether this box may be
# released onto. A server whose dumps never leave it is one lost disk away
# from losing every one of them, and it looks perfectly healthy until that
# day — so the release, which somebody is watching, is where it is stopped.
# Says which way the dumps leave, or why here they need not; otherwise fails
# and says what to write.
offsite_ready() {
  local mode reason status=0 file="$STACK/.backup.env"

  if [ -n "$CONFIG_ERROR" ]; then
    echo "offsite: $CONFIG_ERROR; nothing in it can be relied on"
    return 1
  fi

  mode=$(offsite_mode)

  case $mode in
    command)
      echo "offsite: OFFSITE_CMD"
      return 0
      ;;
    restic)
      if [ -z "${RESTIC_PASSWORD:-}" ] && [ -z "${RESTIC_PASSWORD_FILE:-}" ] && [ -z "${RESTIC_PASSWORD_COMMAND:-}" ]; then
        echo "offsite: RESTIC_REPOSITORY is set in $file and RESTIC_PASSWORD is not; restic sends nothing without it"
        return 1
      fi

      echo "offsite: restic, $RESTIC_REPOSITORY"
      return 0
      ;;
  esac

  reason=$(offsite_waiver) || status=$?

  if [ "$status" -eq 0 ]; then
    echo "WARNING offsite: not configured, and $file says it is not needed here: $reason"
    echo "WARNING every dump of this box stays on the disk it is a backup of"
    return 0
  fi

  echo "offsite: not configured — the nightly dumps would never leave this box."

  if [ "$status" -eq 2 ]; then
    echo "OFFSITE_NOT_NEEDED in $file says '$OFFSITE_NOT_NEEDED', which is not a reason: write why this box needs no copy elsewhere."
  fi

  cat <<EOF
Write where they go into $file (docker/backup.env.example describes it):
  RESTIC_REPOSITORY, RESTIC_PASSWORD, AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY,
  or OFFSITE_CMD, a command of your own.
On a box whose data nobody will want back, say so there instead, with the reason:
  OFFSITE_NOT_NEEDED='a test stand; its database is thrown away'
README, «Копия вне сервера», has the steps.
EOF
  return 1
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
