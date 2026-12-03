#!/bin/bash
# The copy of the nightly dumps that is not on this machine.
#
#   offsite.sh push <directory>             send one night's dumps; backup.sh does this
#   offsite.sh list                         the nights that are there, oldest first
#   offsite.sh pull <directory> [snapshot]  bring one night back: the newest, which is
#                                           what the drill asks for, or the one named
#   offsite.sh check                        restic's own check of the repository
#   offsite.sh restic <args...>             any restic command, with this box's settings
#
# Dumps kept on the disk they are dumps of survive a bad migration and
# nothing else: when the machine goes, so does every copy. So each night's
# pair also goes into a restic repository in a bucket somewhere else,
# encrypted before it leaves. Where, and with which keys, is three lines in
# $STACK/.backup.env; docker/backup.env.example has them.
#
# restic is not installed by anybody. It is one static binary, and this
# script fetches the release pinned below into $STACK/bin the first time it
# is needed, checked against the checksum written here. A distribution's
# package would be whatever version that distribution has, installed by root,
# and on a rolling release only as part of upgrading everything else.
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=docker/lib.sh
. "$HERE/lib.sh"

# To move to a newer restic, change the version and both checksums together.
# The checksums are the ones in the SHA256SUMS file of that release, which is
# signed with the key restic publishes.
RESTIC_VERSION=0.20.0
RESTIC_SHA256_linux_amd64=0ccd9fa7885074a24603b051e01bf9bd8b5e45d6a1791e9d9887e9e9372107f7
RESTIC_SHA256_linux_arm64=1188daded239bccb5952a01d2ad33e77a0d3dc34f9d9fc1e7fdda618d44938ef

# Every snapshot this makes carries the tag and a fixed host name, so "the
# newest" means the newest night of these dumps whatever else shares the
# repository, and stays the same lineage on the machine that replaces this
# one.
TAG=shifter-nightly
HOST=shifter

usage() {
  echo "usage: $0 push <directory> | list | pull <directory> [snapshot] | check | restic <args...>" >&2
  exit 64
}

[ "$#" -ge 1 ] || usage

load_config

if [ -n "$CONFIG_ERROR" ]; then
  echo "$CONFIG_ERROR" >&2
  exit 78
fi

if [ -z "${RESTIC_REPOSITORY:-}" ]; then
  echo "RESTIC_REPOSITORY is not set in $STACK/.backup.env (see docker/backup.env.example)" >&2
  exit 78
fi

# Named, so that cron's bare environment and a login shell use the same one.
export RESTIC_CACHE_DIR=${RESTIC_CACHE_DIR:-$STACK/.cache/restic}

sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | cut -d' ' -f1
  else
    shasum -a 256 "$1" | cut -d' ' -f1
  fi
}

# Prints the path of the restic to run, fetching the pinned release first if
# this box does not have it yet. RESTIC_BIN in .backup.env names another one
# instead.
restic_path() {
  local platform want got bin tmp

  if [ -n "${RESTIC_BIN:-}" ]; then
    echo "$RESTIC_BIN"
    return 0
  fi

  case "$(uname -s) $(uname -m)" in
    'Linux x86_64')                  platform=linux_amd64; want=$RESTIC_SHA256_linux_amd64 ;;
    'Linux aarch64' | 'Linux arm64') platform=linux_arm64; want=$RESTIC_SHA256_linux_arm64 ;;
    *)
      echo "no pinned restic build for $(uname -s) $(uname -m); name one with RESTIC_BIN in .backup.env" >&2
      return 1
      ;;
  esac

  bin="$STACK/bin/restic-$RESTIC_VERSION"

  if [ ! -x "$bin" ]; then
    mkdir -p "$STACK/bin"
    tmp=$(mktemp "$STACK/bin/.fetch.XXXXXX")

    if ! curl -fsSL --retry 3 -m 300 -o "$tmp" \
         "https://github.com/restic/restic/releases/download/v$RESTIC_VERSION/restic_${RESTIC_VERSION}_$platform.bz2"; then
      rm -f "$tmp"
      echo "restic $RESTIC_VERSION could not be downloaded" >&2
      return 1
    fi

    got=$(sha256_of "$tmp")

    if [ "$got" != "$want" ]; then
      rm -f "$tmp"
      echo "the downloaded restic $RESTIC_VERSION has checksum $got, not the pinned $want; not installed" >&2
      return 1
    fi

    # Unpacked beside its final name and moved, so a run that is interrupted
    # here leaves no half a binary under the name the next run would execute.
    if ! bunzip2 -c "$tmp" > "$tmp.bin"; then
      rm -f "$tmp" "$tmp.bin"
      echo "the downloaded restic $RESTIC_VERSION could not be unpacked (is bzip2 installed?)" >&2
      return 1
    fi

    chmod 755 "$tmp.bin"
    mv "$tmp.bin" "$bin"
    rm -f "$tmp"

    # The release this replaced, if there was one.
    find "$STACK/bin" -maxdepth 1 -type f -name 'restic-*' ! -name "restic-$RESTIC_VERSION" -exec rm -f {} +
  fi

  echo "$bin"
}

RESTIC=$(restic_path)

# The first night makes the repository. Only when restic itself says there is
# none (exit 10): any other failure to open it — a wrong password, a bucket
# that cannot be reached — must stop here rather than start a second, empty
# repository beside the real one.
ensure_repository() {
  local status=0 said

  said=$("$RESTIC" --no-lock cat config 2>&1 >/dev/null </dev/null) || status=$?

  if [ "$status" -eq 10 ]; then
    echo "no repository there yet; creating it"
    "$RESTIC" init --quiet </dev/null
  elif [ "$status" -ne 0 ]; then
    printf '%s\n' "$said" >&2
    return "$status"
  fi
}

# Only the push takes a lock in the repository. A lock is a file written
# there and removed afterwards, and reading the copy back should ask nothing
# of the bucket but to be read.
case $1 in
  push)
    if [ "$#" -ne 2 ] || [ ! -d "$2" ]; then
      usage
    fi
    ensure_repository
    # Only its last line, "snapshot <id> saved": the rest is counts of files.
    "$RESTIC" backup --tag "$TAG" --host "$HOST" "$2" </dev/null | tail -n 1
    ;;

  list)
    [ "$#" -eq 1 ] || usage
    "$RESTIC" --no-lock snapshots --tag "$TAG" --host "$HOST" </dev/null
    ;;

  pull)
    if [ "$#" -lt 2 ] || [ "$#" -gt 3 ]; then
      usage
    fi
    mkdir -p "$2"
    # A snapshot named by its id is that snapshot and nothing else. Only
    # "latest" is a question, and the tag and the host are what it is asked
    # about.
    if [ "${3:-latest}" = latest ]; then
      "$RESTIC" --no-lock restore latest --tag "$TAG" --host "$HOST" --target "$2" </dev/null | tail -n 1
    else
      "$RESTIC" --no-lock restore "$3" --target "$2" </dev/null | tail -n 1
    fi
    ;;

  check)
    "$RESTIC" --no-lock check --quiet </dev/null
    ;;

  restic)
    shift
    exec "$RESTIC" "$@"
    ;;

  *)
    usage
    ;;
esac
