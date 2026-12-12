#!/bin/bash
# What a machine outside may ask this box for, over SSH, with the key it was
# given for that: the nights there are, and a finished night's dumps. Nothing
# else — not a shell, not a file outside backups/, not a single write.
#
# It is never run by hand. sshd runs it in place of whatever the key's holder
# asked for, because the key's line in authorized_keys says so:
#
#   restrict,command="bash /opt/shifter/docker/pull-serve.sh" ssh-ed25519 AAAA… shifter-pull
#
# and puts what was asked in SSH_ORIGINAL_COMMAND, which is read here as data
# and never run. scripts/pull-backup.sh, on the machine outside, is what asks,
# and prints that line ("pull-backup.sh grant"); README, «Второй путь копии»,
# has the steps.
#
# Why a second road at all: docker/offsite.sh sends the dumps away when this
# box runs it. A box that is gone, or in somebody else's hands, sends nothing,
# and a machine that fetches for itself does not have to trust it to.
#
#   nights          every night under backups/, oldest first, each followed
#                   by "complete" — its dump has been checked and named — or
#                   "partial", a night still being written or one that failed
#   night <date>    that night's finished dumps, as a tar stream on stdout
set -uo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
BACKUPS=$(dirname "$HERE")/backups

refuse() {
  echo "pull-serve: $*" >&2
  exit 1
}

# Split on blanks and nothing else: no globbing, so a * asked for stays a *.
set -f
# shellcheck disable=SC2086
set -- ${SSH_ORIGINAL_COMMAND:-}
set +f

[ -d "$BACKUPS" ] || refuse "there is no $BACKUPS on this box"

# Said here rather than read as an empty list: the machine outside would
# take that for a server that stopped making dumps. backups/ is opened to
# this user by its group, once, by root (README, «Второй путь копии»).
[ -r "$BACKUPS" ] && [ -x "$BACKUPS" ] \
  || refuse "$(id -un) cannot read $BACKUPS: it is not in the group of backups/ (README, «Второй путь копии»)"

case "$#:${1:-}" in
  1:nights)
    find "$BACKUPS" -mindepth 1 -maxdepth 1 -type d \
      -name '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]' 2>/dev/null \
      | sort | while IFS= read -r dir; do
          if [ -f "$dir/shifter.sql.gz" ]; then
            echo "$(basename "$dir") complete"
          else
            echo "$(basename "$dir") partial"
          fi
        done
    ;;

  2:night)
    # A date and nothing that could climb out of backups/.
    [[ $2 =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}$ ]] || refuse "not a night: $2"
    dir=$BACKUPS/$2
    [ -f "$dir/shifter.sql.gz" ] || refuse "the night $2 has no finished dump"

    # Only what backup.sh named once it had checked it: never a *.part.
    cd "$dir" || refuse "the night $2 cannot be read"
    files=()
    for file in *.sql.gz; do
      [ -f "$file" ] && files+=("$file")
    done

    exec tar -cf - -- "${files[@]}"
    ;;

  *)
    refuse "only 'nights' and 'night <yyyy-mm-dd>' are answered here"
    ;;
esac
