#!/bin/bash
# Looks this box over and says what it found.
#
#   watch.sh            run the checks; every ten minutes, from cron
#   watch.sh report     what the last run found, in full, for whoever is here
#   watch.sh verdict    whether there is anything to tell; for a public log,
#                       and it marks what it told as told — a person asks
#                       for the report
#
# Everything this box knew about its own trouble used to be a line in a file
# on the box: a dump that failed, a drill that failed, a disk filling up
# between two releases, a container that Docker quietly restarted. Somebody
# had to log in and read, and nobody logs in to a machine that seems fine.
#
# So the checks run here on a timer, and what they find goes three ways:
#   - backups/watch.log gets the findings whenever they change;
#   - WATCH_PING_URL in .backup.env, when set, is pinged on every run — as a
#     failure, with the findings, when there is something to tell. The service
#     behind it tells the owner within minutes, and tells them as well when
#     the pings stop coming;
#   - "verdict" answers the Uptime workflow, which goes red and so mails the
#     owner without anybody having set anything up. That workflow's log is
#     public, which is why the verdict never says what was found, only that
#     something was.
#
# Three kinds of finding, and how often each is told:
#   !  a problem: wrong now, told for as long as it stays wrong;
#   *  an event: something that happened and is over, a restart — told once;
#   ~  a reminder: something that is due, an operating system not upgraded
#      for a month — told once a week. Said every ten minutes it would be the
#      noise that hides the first real problem. Dumps with nowhere to go are
#      a reminder told once a day: every day of it is a day whose data the
#      loss of one disk takes away, and a week is too long to hear that once.
#
# No `set -e`: a check that cannot run is a finding, not a reason to stop
# looking at everything else.
set -uo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=docker/lib.sh
. "$HERE/lib.sh"

REPORT=$STATUS/watch.report
EVENTS=$STATUS/watch.events

# How long an event stays in the report for somebody who comes to read it.
HOLD_DAYS=7

now=$(date -u +%s)
week=$(date -u +%G-%V)

# How often the reminders standing now are to be told: once a week, or once
# a day when one of them is to be told daily. The run works it out and leaves
# it here for the verdict, which does not run the checks. A file of this name
# from before it existed is simply absent, and means the week.
PERIOD=$STATUS/watch.remind-period

daily() { [ "$(cat "$PERIOD" 2>/dev/null)" = day ]; }

# What is written down when the reminders are told: the week, and the day
# too when they are told daily. A daily one that is put right leaves the
# weekly ones beside it already told this week, rather than told again the
# same day under a key that only looked new.
remind_stamp() {
  if daily; then
    echo "$week $(date -u +%F)"
  else
    echo "$week"
  fi
}

# reminded <file> — whether the reminders were told in the period they are
# told in now. A file from before held one key, a week or a day, alone.
reminded() {
  local told_week='' told_day=''

  if [ -f "$1" ]; then
    read -r told_week told_day < "$1" || true
  fi

  if daily; then
    [ "${told_day:-$told_week}" = "$(date -u +%F)" ]
  else
    [ "$told_week" = "$week" ]
  fi
}

# The first line of a file when it is a whole number, and nothing otherwise.
number_in() {
  local value=

  if [ -f "$1" ]; then
    read -r value < "$1" || true
  fi

  case $value in
    '' | *[!0-9]*) ;;
    *) echo "$value" ;;
  esac
}

findings() { grep -c "^$1 " "$REPORT" 2>/dev/null || true; }

# ==== Reading the last report ====

case "${1:-run}" in
  run) ;;

  report)
    if [ ! -f "$REPORT" ]; then
      echo "watch: no report yet; cron has not run docker/watch.sh on this box"
      exit 1
    fi

    cat "$REPORT"
    exit 0
    ;;

  verdict)
    if [ ! -f "$REPORT" ]; then
      echo "watch: no report yet; cron has not run docker/watch.sh on this box"
      exit 1
    fi

    age=$(( (now - $(mtime "$REPORT")) / 60 ))

    if [ "$age" -gt 30 ]; then
      echo "watch: the last report is $age minutes old; cron is no longer running docker/watch.sh"
      exit 1
    fi

    tell=0

    if [ "$(findings '!')" -gt 0 ]; then
      tell=1
    fi

    # An event is told by the first asking after it and not again: whoever
    # asks comes by a few times a day, and an answer that stayed red for as
    # long as the event is remembered would be a day of mail about something
    # that was over before the first of it arrived.
    newest=$(tail -n 1 "$EVENTS" 2>/dev/null | cut -d'|' -f1)
    told=$(number_in "$STATUS/watch.told-event")

    case $newest in
      '' | *[!0-9]*) ;;
      *)
        if [ "$newest" -gt "${told:-0}" ]; then
          tell=1
          echo "$newest" > "$STATUS/watch.told-event"
        fi
        ;;
    esac

    # The file keeps the name it had while every reminder was weekly; what
    # is in it now is the week they were told in, and the day too when they
    # are told daily (remind_stamp).
    if [ "$(findings '~')" -gt 0 ]; then
      if ! reminded "$STATUS/watch.told-week"; then
        tell=1
      fi

      # Told with anything else that is told: they are all in one report.
      if [ "$tell" -eq 1 ]; then
        remind_stamp > "$STATUS/watch.told-week"
      fi
    fi

    if [ "$tell" -eq 1 ]; then
      echo "watch: the server has something to report. This log is public, so what it is stays on the server: /opt/shifter/docker/watch.sh report"
      exit 1
    fi

    echo "watch: nothing new to report (checked $age minutes ago)"
    exit 0
    ;;

  *)
    echo "usage: $0 [report | verdict]" >&2
    exit 64
    ;;
esac

# ==== Running the checks ====

mkdir -p "$STATUS" || exit 1

# One at a time. A run that is still going when the next is due is waiting
# for something, and a second one would wait for the same thing beside it.
if command -v flock >/dev/null 2>&1; then
  exec 8>>"$STATUS/watch.lock"
  flock -n 8 || exit 0
fi

load_config

# Two things scripts/host-check.sh sets and nothing on a server does: which
# services there are to look at, for a stack that is only a database, and a
# directory to read the host's own files from in place of /.
SERVICES=${WATCH_SERVICES:-db shifter proxy}
ROOT=${WATCH_HOST_ROOT:-}

WORK=$(mktemp -d) || exit 1
trap 'rm -rf "$WORK"' EXIT

: > "$WORK/now"
fresh=0

problem() { printf '! %s\n' "$*" >> "$WORK/now"; }
reminder() { printf '~ %s\n' "$*" >> "$WORK/now"; }

daily_reminder() {
  reminder "$@"
  : > "$WORK/daily"
}

event() {
  printf '%s|%s|%s\n' "$now" "$(date -u +%Y-%m-%dT%H:%MZ)" "$*" >> "$EVENTS"
  fresh=$((fresh + 1))
}

# Nothing here is allowed to take longer than this many seconds: neither a
# docker that has stopped answering nor a port that never does.
if command -v timeout >/dev/null 2>&1; then
  DOCKER_LIMIT=30
fi

limited() {
  if [ -n "${DOCKER_LIMIT:-}" ]; then
    timeout "$DOCKER_LIMIT" "$@"
  else
    "$@"
  fi
}

# setting <NAME> <default> — a limit from .backup.env, or the default when
# what is written there is not a whole number. Said as a finding: a limit
# that cannot be read would otherwise be a check that never fires.
setting() {
  local value=${!1:-$2}

  case $value in
    '' | *[!0-9]*)
      problem "settings: $1 is '$value', not a whole number; $2 is used"
      value=$2
      ;;
  esac

  echo "$value"
}

# Seconds since the watch first looked for <name>. A job that has not
# reported yet is not late until it has had the time to run once.
known_for() {
  local mark="$STATUS/$1.since" since

  [ -f "$mark" ] || echo "$now" > "$mark"
  since=$(number_in "$mark")
  echo $(( now - ${since:-$now} ))
}

# read_status <job> — the line record wrote: when, and how it ended.
read_status() {
  at_epoch='' at='' result='' text=''

  [ -f "$STATUS/$1" ] || return 1
  read -r at_epoch at result text < "$STATUS/$1" || true

  case $at_epoch in
    '' | *[!0-9]*) return 1 ;;
  esac
}

# Whole days from a yyyy-mm-dd to now, without asking date(1) to parse one.
days_since() {
  awk -v day="$1" -v now="$now" 'BEGIN {
    split(day, part, "-")
    y = part[1] + 0; m = part[2] + 0; d = part[3] + 0
    if (m <= 2) { y -= 1; m += 12 }
    epoch_day = 365 * y + int(y / 4) - int(y / 100) + int(y / 400) \
                + int((153 * (m - 3) + 2) / 5) + d - 719469
    print int(now / 86400) - epoch_day
  }'
}

check_disk() {
  local limit seen=' ' path fs pct mount

  limit=$(setting WATCH_DISK_PCT 80)

  # Where the dumps, the images and the database, and the system's journal
  # are. On a box with one disk that is one filesystem asked four times.
  for path in / "$STACK" /var/lib/docker /var/log; do
    [ -e "$path" ] || continue

    read -r fs pct mount <<EOF
$(df -P "$path" 2>/dev/null | awk 'NR == 2 { print $1, $5, $6 }')
EOF
    pct=${pct%\%}

    case $pct in
      '' | *[!0-9]*) continue ;;
    esac

    # One filesystem is one finding, however many of these paths are on it.
    case $seen in
      *" $fs "*) continue ;;
    esac
    seen="$seen$fs "

    if [ "$pct" -ge "$limit" ]; then
      problem "disk: $mount is $pct% full (the limit is $limit%)"
    fi
  done
}

check_backup() {
  local limit newest age mode mark reason status=0

  limit=$(setting WATCH_BACKUP_HOURS 26)
  newest=$(newest_dump)

  if [ -n "$newest" ]; then
    age=$(( (now - $(mtime "$newest")) / 3600 ))

    if [ "$age" -ge "$limit" ]; then
      problem "backup: the newest dump is $age hours old (the limit is $limit)"
    fi
  elif [ "$(known_for backup)" -ge $(( limit * 3600 )) ]; then
    problem "backup: there is no dump on this disk at all"
  fi

  if read_status backup && [ "$result" != ok ]; then
    problem "backup: the last run failed at $at ($text); see backups/backup.log"
  fi

  if [ -n "$CONFIG_ERROR" ]; then
    problem "settings: $CONFIG_ERROR"
  fi

  # It holds the key to the offsite copy and the password that opens it.
  if [ -n "$(find "$STACK/.backup.env" -maxdepth 0 -perm -004 2>/dev/null)" ]; then
    problem "settings: .backup.env can be read by every user of this box; chmod 600 it"
  fi

  mode=$(offsite_mode)

  # When each way of sending was first seen configured: what was late under
  # one is not late under the one that replaced it.
  for mark in "$STATUS"/offsite.*.since; do
    [ "$mark" = "$STATUS/offsite.$mode.since" ] || rm -f "$mark"
  done

  case $mode in
    none)
      # A stand that says why it needs no copy is reminded weekly that it has
      # none, like anything else that is due. A box that says nothing is
      # reminded every day, and docker/release.sh will not release onto it.
      reason=$(offsite_waiver) || status=$?

      if [ "$status" -eq 0 ]; then
        reminder "offsite: not configured; .backup.env says it is not needed here: $reason"
      elif [ "$status" -eq 2 ]; then
        daily_reminder "offsite: not configured — every dump is on the disk it is a backup of; OFFSITE_NOT_NEEDED in .backup.env is not a reason, and no release will go out until it gives one (docker/backup.env.example)"
      else
        daily_reminder "offsite: not configured — every dump is on the disk it is a backup of, and no release will go out until .backup.env says where they go (docker/backup.env.example)"
      fi
      ;;
    *)
      # Held to the same age as the dump itself, and not only to its last
      # word: a copy that stopped being sent without ever saying FAIL — a
      # backup.sh from before any of this, put back by a rollback, does
      # exactly that — would otherwise read as fine for as long as the
      # last "ok" stayed in place.
      if read_status offsite; then
        age=$(( (now - at_epoch) / 3600 ))

        if [ "$result" = FAIL ]; then
          problem "offsite: the last upload failed at $at ($text); see backups/backup.log"
        elif [ "$age" -ge "$limit" ] && [ "$(known_for "offsite.$mode")" -ge $(( limit * 3600 )) ]; then
          problem "offsite: nothing has left this machine for $age hours (the limit is $limit); see backups/backup.log"
        fi
      elif [ "$(known_for "offsite.$mode")" -ge $(( limit * 3600 )) ]; then
        problem "offsite: nothing has left this machine since it was configured; see backups/backup.log"
      fi
      ;;
  esac
}

# drill_due <job> <what to call it> <days allowed between two passes> [seconds
# since the drill has had something to restore]
drill_due() {
  local job=$1 name=$2 limit=$3 possible=${4:-} days

  if read_status "$job"; then
    days=$(( (now - at_epoch) / 86400 ))

    case $result in
      ok)
        if [ "$days" -gt "$limit" ]; then
          problem "$name: the last one that passed was $days days ago (the limit is $limit)"
        fi
        ;;
      unset)
        # It last ran when there was nothing for it to restore, and there is
        # now. Late only once it has had the time to run since then: an
        # offsite copy set up today is not a month-old drill that never ran.
        if [ -n "$possible" ] && [ "$possible" -lt $(( now - at_epoch )) ]; then
          days=$(( possible / 86400 ))
        fi

        if [ "$days" -gt "$limit" ]; then
          problem "$name: it has not run for $days days (the limit is $limit)"
        fi
        ;;
      *)
        problem "$name: FAILED at $at ($text); see backups/restore-drill.log"
        ;;
    esac
  elif [ "$(known_for "$job")" -gt $(( limit * 86400 )) ]; then
    problem "$name: it has not run once in $limit days"
  fi
}

check_drills() {
  drill_due restore-drill "restore drill" "$(setting WATCH_DRILL_DAYS 8)"

  if [ "$(offsite_mode)" = restic ]; then
    drill_due restore-drill-offsite "offsite restore drill" "$(setting WATCH_OFFSITE_DRILL_DAYS 32)" "$(known_for offsite.restic)"
  fi
}

# The machine itself going down and coming back is one event, not three
# restarted containers. The time of the boot is worked out from the uptime on
# every run and so moves by a second or two; a real boot moves it by minutes.
rebooted=0

check_boot() {
  local boot last

  [ -r "$ROOT/proc/uptime" ] || return
  boot=$(awk -v now="$now" '{ print int(now - $1) }' "$ROOT/proc/uptime" 2>/dev/null)

  case $boot in
    '' | *[!0-9]*) return ;;
  esac

  last=$(number_in "$STATUS/watch.boot")

  if [ -n "$last" ] && [ "$boot" -gt $(( last + 300 )) ]; then
    event "host: the server was restarted $(( (now - boot) / 60 )) minutes ago"
    rebooted=1

    # What the containers were before the boot is nothing to compare with
    # after it, on this run or on the one that first finds Docker back up.
    rm -f "$STATUS/watch.containers"
  fi

  echo "$boot" > "$STATUS/watch.boot"
}

# Held by a release from before it logs in to the registry until it is done.
release_running() {
  command -v flock >/dev/null 2>&1 || return 1
  [ -e "$STACK/.release.lock" ] || return 1
  ! flock -n "$STACK/.release.lock" true
}

check_containers() {
  local ids state service line before
  local id running health restarts started oom was_id was_restarts was_started was_oom

  if ! command -v docker >/dev/null 2>&1; then
    problem "docker: the command is not there"
    return
  fi

  # A release stops and starts containers on purpose, and says for itself
  # whether it worked.
  if release_running; then
    return
  fi

  if ! ids=$(compose ps -aq 2>/dev/null) || [ -z "$ids" ]; then
    problem "docker: the stack's containers could not be listed"
    return
  fi

  # Health through index: a container with no healthcheck (the proxy, the
  # migration) has no Health at all, and Docker 29 reads the template against
  # the raw JSON, where .State.Health is then a missing key and an error that
  # took the whole stack unread with it. index gives nothing instead.
  # shellcheck disable=SC2086
  if ! state=$(limited docker inspect -f \
      '{{index .Config.Labels "com.docker.compose.service"}}|{{.Id}}|{{.State.Running}}|{{with index .State "Health"}}{{.Status}}{{else}}none{{end}}|{{.RestartCount}}|{{.State.StartedAt}}|{{.State.OOMKilled}}|{{index .Config.Labels "com.docker.compose.oneoff"}}' \
      $ids 2>/dev/null); then
    problem "docker: the stack's containers could not be inspected"
    return
  fi

  # One may have begun while this was looking.
  if release_running; then
    return
  fi

  # A container somebody started with "compose run" carries the service's
  # name too, and is not the service.
  state=$(printf '%s\n' "$state" | awk -F'|' '$8 != "True"')

  for service in $SERVICES; do
    line=$(printf '%s\n' "$state" | awk -F'|' -v service="$service" '$1 == service' | tail -n 1)

    if [ -z "$line" ]; then
      problem "containers: $service has no container"
      continue
    fi

    IFS='|' read -r _ id running health restarts started oom _ <<EOF
$line
EOF

    if [ "$running" != true ]; then
      if [ "$oom" = true ]; then
        problem "containers: $service is down, killed for running out of memory"
      else
        problem "containers: $service is not running"
      fi
    elif [ "$health" = unhealthy ]; then
      problem "containers: $service is running and unhealthy"
    fi

    # Against what the last run saw, for the same container: a new one is a
    # release, and that is no finding at all. Docker bringing a container
    # back after it died counts the times it has; anything else that starts
    # it again — a restart by hand, the Docker daemon's own — only moves the
    # time it started.
    [ "$rebooted" -eq 0 ] || continue

    before=$(awk -F'|' -v service="$service" '$1 == service' "$STATUS/watch.containers" 2>/dev/null | tail -n 1)
    [ -n "$before" ] || continue

    IFS='|' read -r _ was_id _ _ was_restarts was_started was_oom _ <<EOF
$before
EOF

    [ "$was_id" = "$id" ] || continue

    case $restarts$was_restarts in
      '' | *[!0-9]*) continue ;;
    esac

    if [ "$restarts" -gt "$was_restarts" ]; then
      if [ "$oom" = true ]; then
        event "containers: $service ran out of memory and Docker restarted it ($(( restarts - was_restarts )) time(s))"
      else
        event "containers: $service stopped by itself and Docker restarted it ($(( restarts - was_restarts )) time(s)); a crash, or out of memory"
      fi
    elif [ "$started" != "$was_started" ]; then
      event "containers: $service was restarted without a release"
    elif [ "$oom" = true ] && [ "$was_oom" != true ]; then
      event "containers: a process inside $service was killed for running out of memory"
    fi
  done

  printf '%s\n' "$state" > "$STATUS/watch.containers.new" \
    && mv "$STATUS/watch.containers.new" "$STATUS/watch.containers"
}

# The names Caddy serves, out of the one line of the stack's .env that says
# so, each with its port when it names one. A bare ":80" is no name and has no
# certificate.
site_names() {
  # shellcheck disable=SC2020
  { grep -m1 '^SITE_ADDRESS=' "$STACK/.env" 2>/dev/null || true; } \
    | cut -d= -f2- | tr -d "\"'" | tr ', ' '\n\n' \
    | sed -e 's|^https\{0,1\}://||' -e 's|/.*$||' \
    | { grep -E '^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?(:[0-9]+)?$' || true; }
}

# Caddy renews by itself and says nothing when it cannot. Asked from here the
# way a browser asks; a name that cannot be reached from the box itself is
# left to the probes outside, whose job reachability is.
check_certificates() {
  local days site name port pem

  command -v openssl >/dev/null 2>&1 || return
  days=$(setting WATCH_CERT_DAYS 14)

  for site in $(site_names); do
    name=${site%:*}
    port=443

    case $site in
      *:*) port=${site##*:} ;;
    esac

    pem=$(limited openssl s_client -connect "$name:$port" -servername "$name" </dev/null 2>/dev/null \
            | openssl x509 2>/dev/null) || continue
    [ -n "$pem" ] || continue

    if ! printf '%s\n' "$pem" | openssl x509 -noout -checkend $(( days * 86400 )) >/dev/null 2>&1; then
      problem "certificate: the one for $name runs out within $days days ($(printf '%s\n' "$pem" | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2))"
    fi
  done
}

# The operating system is upgraded by a person, to a schedule (README,
# «Обновление ОС сервера»). This says when that is due.
check_host() {
  local log=$ROOT/var/log/pacman.log modules=$ROOT/usr/lib/modules
  local limit last days

  limit=$(setting WATCH_UPGRADE_DAYS 30)

  if [ -r "$log" ]; then
    last=$(grep -F 'starting full system upgrade' "$log" | tail -n 1 \
             | sed -n 's/^\[\([0-9]\{4\}-[0-9]\{2\}-[0-9]\{2\}\).*/\1/p')

    if [ -z "$last" ]; then
      reminder "host: no full system upgrade is on record (README, «Обновление ОС сервера»)"
    else
      days=$(days_since "$last")

      if [ "$days" -gt "$limit" ]; then
        reminder "host: the last full system upgrade was $days days ago (the limit is $limit; README, «Обновление ОС сервера»)"
      fi
    fi
  elif [ -r "$ROOT/var/lib/dpkg/status" ]; then
    days=$(( (now - $(mtime "$ROOT/var/lib/dpkg/status")) / 86400 ))

    if [ "$days" -gt "$limit" ]; then
      reminder "host: no package has been installed or upgraded for $days days (the limit is $limit; README, «Обновление ОС сервера»)"
    fi
  fi

  # An upgraded kernel takes the running one's modules away with it, and from
  # then until the reboot Docker cannot load one it has not loaded yet. Only
  # where a kernel is installed at all: a box that boots its provider's has
  # no modules of its own to compare with.
  if [ -n "$(find "$modules" -mindepth 1 -maxdepth 1 -type d 2>/dev/null | head -n 1)" ] \
     && [ ! -d "$modules/$(uname -r)" ]; then
    problem "host: the running kernel is no longer the installed one; reboot (README, «Обновление ОС сервера»)"
  elif [ -e "$ROOT/var/run/reboot-required" ]; then
    reminder "host: an upgrade is waiting for a reboot (README, «Обновление ОС сервера»)"
  fi
}

# docker/pull-release.sh, on a box that fetches its own releases. A release
# it tried and that failed is not tried again, so it is a problem for as long
# as the record of it stands, whether or not the box still fetches. Otherwise,
# while PULL_RELEASE is on: GitHub not answering it for an hour, and a commit
# that passed its checks an hour ago and is still not running here.
check_pull_release() {
  local sha='' at='' text='' candidate='' since='' tag minutes

  if [ -f "$STACK/.pull-release.failed" ]; then
    read -r sha _ at text < "$STACK/.pull-release.failed" || true
    problem "pull-release: the release of $sha failed at $at (${text:-no reason given}) and is not tried again; see backups/pull-release.log (README, «Сервер забирает выпуск сам»)"
  fi

  if ! pull_release_on; then
    rm -f "$STATUS/pull-release.since"

    case ${PULL_RELEASE:-off} in
      off) ;;
      *) problem "settings: PULL_RELEASE is '$PULL_RELEASE'; only on switches it on, and this box does not fetch its releases" ;;
    esac
    return
  fi

  # Somebody stopped it on purpose, for a rollback or a release by hand. Not
  # a problem, and not to be forgotten either.
  if [ -e "$STACK/.pull-paused" ]; then
    # The hour starts again from the end of the pause.
    rm -f "$STATUS/pull-release.since"
    reminder "pull-release: paused since $(date -u -r "$STACK/.pull-paused" +%Y-%m-%dT%H:%MZ 2>/dev/null); this box takes no release until .pull-paused is removed"
    return
  fi

  if [ ! -f "$STATUS/pull-release.candidate" ]; then
    if [ "$(known_for pull-release)" -ge 3600 ]; then
      problem "pull-release: PULL_RELEASE is on and it has not once learned what to release; its crontab line comes with a docker/release.sh, see backups/pull-release.log"
    fi
    return
  fi

  minutes=$(( (now - $(mtime "$STATUS/pull-release.candidate")) / 60 ))
  if [ "$minutes" -ge 60 ]; then
    problem "pull-release: GitHub last told it what to release $minutes minutes ago; see backups/pull-release.log"
  fi

  read -r candidate since < "$STATUS/pull-release.candidate" || true
  tag=$(sed -n 's/^TAG=//p' "$STACK/.env.release" 2>/dev/null | tail -n 1)

  case $since in
    '' | *[!0-9]*) return ;;
  esac

  # The failure above already says why this one is not out.
  if [ -n "$candidate" ] && [ "$candidate" != "$tag" ] && [ "$candidate" != "$sha" ] \
     && [ $(( now - since )) -ge 3600 ]; then
    problem "pull-release: $candidate passed its checks $(( (now - since) / 60 )) minutes ago and this box still runs ${tag:-nothing}; see backups/pull-release.log"
  fi
}

# The ping is checked like everything else, by the run after it. A finding
# that did not get through is said again at once, which is also what sends
# it again. One lost "all is well" is a blip that is over by now, and the
# service at the other end raises its own alarm when they stop arriving; it
# takes three in a row to be worth saying here.
check_ping() {
  local missed

  [ -n "${WATCH_PING_URL:-}" ] || return
  read_status watch-ping && [ "$result" = FAIL ] || return
  missed=$(number_in "$STATUS/watch.ping-missed")

  if [ "$text" = fail ] || [ "${missed:-0}" -ge 3 ]; then
    problem "alerts: the ping to WATCH_PING_URL could not be delivered at $at"
  fi
}

check_disk
check_backup
check_drills
check_boot
check_containers
check_certificates
check_host
check_pull_release
check_ping

# ==== Saying so ====

if [ -f "$EVENTS" ]; then
  awk -F'|' -v oldest=$(( now - HOLD_DAYS * 86400 )) '$1 >= oldest' "$EVENTS" > "$WORK/events" \
    && cat "$WORK/events" > "$EVENTS"
fi

{
  echo "checked $(date -u +%Y-%m-%dT%H:%M:%SZ)"
  cat "$WORK/now"
  awk -F'|' '{ print "* " $2 " " $3 }' "$EVENTS" 2>/dev/null
} > "$WORK/report"

problems=$(grep -c '^! ' "$WORK/now" || true)
reminders=$(grep -c '^~ ' "$WORK/now" || true)

if [ -f "$WORK/daily" ]; then
  echo day > "$PERIOD.new" && mv "$PERIOD.new" "$PERIOD"
else
  echo week > "$PERIOD.new" && mv "$PERIOD.new" "$PERIOD"
fi

# The log gets the findings when they change, not every ten minutes.
if [ ! -f "$REPORT" ] || ! tail -n +2 "$REPORT" | cmp -s - <(tail -n +2 "$WORK/report"); then
  if [ "$(wc -l < "$WORK/report")" -le 1 ]; then
    say "watch: nothing to report"
  else
    say "watch: $problems problem(s), $reminders reminder(s), $fresh new event(s)"

    while IFS= read -r line; do
      say "  $line"
    done < <(tail -n +2 "$WORK/report")
  fi
fi

cp "$WORK/report" "$REPORT.new" && mv "$REPORT.new" "$REPORT"

if [ -n "${WATCH_PING_URL:-}" ]; then
  how=ok

  if [ "$problems" -gt 0 ] || [ "$fresh" -gt 0 ]; then
    how=fail
  fi

  # Named, like the verdict's, for when every reminder was weekly.
  if [ "$reminders" -gt 0 ]; then
    if ! reminded "$STATUS/watch.pinged-week"; then
      how=fail
    fi

    if [ "$how" = fail ]; then
      remind_stamp > "$STATUS/watch.pinged-week"
    fi
  fi

  # The top of the report: what stands now comes before the events that are
  # over, and notify sends the last forty lines of whatever it is given.
  SAID=$(head -n 40 "$WORK/report")

  if notify "$WATCH_PING_URL" "$how"; then
    record watch-ping ok "$how"
    rm -f "$STATUS/watch.ping-missed"
  else
    record watch-ping FAIL "$how"
    missed=$(number_in "$STATUS/watch.ping-missed")
    echo $(( ${missed:-0} + 1 )) > "$STATUS/watch.ping-missed"
  fi
fi

exit 0
