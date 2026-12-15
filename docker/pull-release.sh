#!/usr/bin/env bash
# Fetches the newest release that passed its checks and puts it live, from
# this box, with nothing coming in from outside.
#
#   */5 * * * * /opt/shifter/docker/pull-release.sh >> /opt/shifter/backups/pull-release.log 2>&1 # shifter-pull-release
#
# The Deploy workflow pushes a release in over SSH, which needs the box to
# take a connection from GitHub's runners. A box that takes none can still
# ask: every five minutes this looks up the last successful Deploy run on
# main, and when its commit is not the one running here and is marked
# checked-<sha> in the registry, it fetches that commit's compose.prod.yaml
# and docker/ and runs the same docker/make-room.sh and docker/release.sh the
# workflow does, in the same order: room first, then the files, then the
# release. With DEPLOY_PAUSED set in the repository the workflow still
# builds and checks every push and only skips its SSH steps, so this is the
# whole of a deploy.
#
# The crontab line is written by docker/release.sh, and only while
# .backup.env says PULL_RELEASE=on; a box that Actions releases onto never
# gets it. The first release onto a box is by hand, with docker/release.sh,
# because that is what writes the line.
#
# Everything it asks for is public and asked anonymously: the Actions API,
# the registry's pull token, and the commit's files from codeload. Nothing
# here holds a credential.
#
# Files it reads and writes in the stack, all of them for a person too:
#
#   .pull-paused           present: do nothing at all. For a rollback and for
#                          any release done by hand, which this would
#                          otherwise replace with the newest one within five
#                          minutes.
#   .pull-release.failed   the release that failed: "<sha> <epoch> <time>
#                          <why>". That commit is not tried again — a release
#                          that fails once fails the same way every five
#                          minutes, taking the site down each time. A newer
#                          commit is tried; deleting the file tries this one
#                          again. docker/watch.sh reports it while it stands.
#   status/pull-release.candidate
#                          the newest checked commit and when it was first
#                          seen; its mtime is the last time GitHub answered.
#                          docker/watch.sh reads it to tell a box that has
#                          fallen behind.
#
# A run that only found nothing new says so at most once a day, so the log
# is a list of what happened rather than a clock.
set -euo pipefail

STACK=${STACK:-/opt/shifter}

HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=docker/lib.sh
. "$HERE/lib.sh"

# Whose releases these are. The images and the repository are the ones the
# Deploy workflow builds and checks; IMAGES is what make-room.sh and
# release.sh take, written as compose.prod.yaml's REGISTRY.
REPO=4booser/Shifter
IMAGES=ghcr.io/4booser

PAUSED=$STACK/.pull-paused
FAILED=$STACK/.pull-release.failed
CANDIDATE=$STATUS/pull-release.candidate
QUIET=$STATUS/pull-release.quiet

# Seconds any one request may take. The tarball is a few megabytes; the
# limit is for a network that answers nothing at all, so that the next run
# from cron does not start behind this one.
LIMIT=60
TARBALL_LIMIT=300

# Exits: 0 when nothing needed doing, or was to be done, or the release went
# out; 1 when the release failed; 69 when GitHub or the registry could not be asked; 75 when
# another release held the box for five minutes; 78 when there is nothing on
# this box to compare with.

# quiet <kind> <line> — said once a day for each kind, and not at all on the
# other runs of that day.
quiet() {
  local today stamp=

  today="$1 $(date -u +%F)"
  if [ -f "$QUIET" ]; then
    read -r stamp < "$QUIET" || true
  fi

  if [ "$stamp" != "$today" ]; then
    say "$2"
    mkdir -p "$STATUS" && echo "$today" > "$QUIET"
  fi
}

# unreachable <what failed> — nothing on the box has been touched.
unreachable() {
  say "pull-release: $*; nothing on this box was changed"
  exit 69
}

# The TAG the box runs now, out of .env.release; empty when there is none.
running() {
  { sed -n 's/^TAG=//p' "$STACK/.env.release" 2>/dev/null || true; } | tail -n 1
}

# The failed release's sha, when there is one.
failed_sha() {
  local sha=

  if [ -f "$FAILED" ]; then
    read -r sha _ < "$FAILED" || true
  fi
  echo "$sha"
}

# fail <sha> <why> — written down so that it is not tried again.
fail() {
  printf '%s %s %s %s\n' "$1" "$(date -u +%s)" "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$2" > "$FAILED.new" \
    && mv "$FAILED.new" "$FAILED"
  say "pull-release: $1 failed: $2; it is not tried again until a newer commit passes its checks or $FAILED is deleted"
  exit 1
}

# last_run <query> — the newest successful Deploy run the query finds: its
# head_sha and its run_number, on one line, and nothing else from the answer;
# a blank line when there is none. Read without jq, which neither Arch nor
# Debian installs by default. The first of each name in the answer is the
# run's own: a pull request in it has a "sha" and a "number", never these.
last_run() {
  local body sha number

  body=$(curl -fs -m "$LIMIT" -H 'Accept: application/vnd.github+json' \
           "https://api.github.com/repos/$REPO/actions/workflows/deploy.yml/runs?$1&status=success&per_page=1") \
    || return 1

  sha=$(printf '%s\n' "$body" | sed -n 's/.*"head_sha"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | sed -n 1p)
  number=$(printf '%s\n' "$body" | sed -n 's/.*"run_number"[[:space:]]*:[[:space:]]*\([0-9][0-9]*\).*/\1/p' | sed -n 1p)
  echo "$sha ${number:-0}"
}

# The run whose commit this box is known to run: "<run_number> <sha>". The
# newest run that succeeded is not always the newest run: while the one that
# shipped what runs here is being re-run, after it was deleted, or for a
# minute when the API answers from behind, the one before it is. Never going
# below this number is what keeps that older commit from being put back over
# a newer one. The first run on a box learns it, and does nothing else.
RUN=$STATUS/pull-release.run

known_run() {
  local number=

  if [ -f "$RUN" ]; then
    read -r number _ < "$RUN" || true
  fi

  case $number in
    '' | *[!0-9]*) echo 0 ;;
    *) echo "$number" ;;
  esac
}

# remember_run <number> <sha> [always] — a number of 0, a run GitHub did not
# name, is written down only when asked to: the first run's lookup, so that
# it is not made again.
remember_run() {
  [ "$1" -gt 0 ] || [ -n "${3:-}" ] || return 0
  printf '%s %s\n' "$1" "$2" > "$RUN.new" && mv "$RUN.new" "$RUN"
}

manifest_types='application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'

# tagged <image> <tag> — the registry's HTTP status for that tag, asked with
# an anonymous pull token: 200 there, 404 not, anything else the registry
# not answering. The images are public, so a token nobody logged in for is
# enough to read them.
tagged() {
  local repo="${IMAGES#ghcr.io/}/$1" token code

  token=$(curl -fs -m "$LIMIT" "https://ghcr.io/token?scope=repository:$repo:pull&service=ghcr.io" \
            | sed -n 's/.*"token"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p') || token=
  if [ -z "$token" ]; then
    echo 000
    return
  fi

  code=$(curl -s -m "$LIMIT" -o /dev/null -w '%{http_code}' -I \
           -H "Authorization: Bearer $token" -H "Accept: $manifest_types" \
           "https://ghcr.io/v2/$repo/manifests/$2") || true
  echo "${code:-000}"
}

main() {
  local sha number tag code first top since=

  log_to "$BACKUPS/pull-release.log"

  # Switched off in .backup.env: nothing at all, from this very run, rather
  # than one more release before the next release.sh takes the crontab line
  # out. In a subshell, as release.sh reads it: the file holds the offsite
  # credentials, and none of them belongs in the environment docker runs in.
  if ! ( load_config && pull_release_on ); then
    quiet off "pull-release: PULL_RELEASE is not on in $STACK/.backup.env; nothing is fetched"
    exit 0
  fi

  if [ -e "$PAUSED" ]; then
    # What was learned before the pause is not news after it: the watch
    # would take it for an hour of GitHub not answering.
    rm -f "$CANDIDATE"
    quiet paused "pull-release: paused by $PAUSED; nothing is fetched while it is there"
    exit 0
  fi

  mkdir -p "$STATUS"

  # One run at a time: a release takes minutes, and cron starts the next one
  # in five whatever this one is doing.
  exec 8>>"$STATUS/pull-release.lock"
  flock -n 8 || exit 0

  tag=$(running)
  if [ -z "$tag" ]; then
    quiet unreleased "pull-release: $STACK/.env.release names no release; the first one onto this box is by hand, with docker/release.sh"
    exit 78
  fi

  # One request to GitHub per run, well inside the sixty an hour it allows
  # an address that does not sign in. The first run on the box spends it on
  # the run of the commit that is running, and releases nothing.
  if [ ! -f "$RUN" ]; then
    if ! read -r sha number < <(last_run "head_sha=$tag"); then
      unreachable "the Deploy run of $tag, which runs here, could not be asked of GitHub"
    fi

    case $number in
      '' | *[!0-9]*) number=0 ;;
    esac

    remember_run "$number" "$tag" always
    if [ "$number" -gt 0 ]; then
      say "pull-release: $tag runs here, from Deploy run $number; no older run is released over it"
    else
      say "pull-release: $tag runs here and GitHub has no successful Deploy run of it; the newest run is released over it"
    fi
    exit 0
  fi

  if ! read -r sha number < <(last_run branch=main) || [ -z "$sha" ]; then
    unreachable "the last successful Deploy run on main could not be asked of GitHub"
  fi

  case $number in
    '' | *[!0-9]*) number=0 ;;
  esac

  if ! [[ "$sha" =~ ^[0-9a-f]{40}$ ]]; then
    unreachable "GitHub's answer names no commit as the last successful Deploy run on main ('$sha')"
  fi

  # When this commit was first seen, kept across runs, so that the watch can
  # tell a box that has stood behind it for an hour. Rewritten on every run
  # that got this far: its mtime is the last time GitHub answered.
  if [ -f "$CANDIDATE" ]; then
    read -r first since < "$CANDIDATE" || true
    [ "$first" = "$sha" ] || since=
  fi
  printf '%s %s\n' "$sha" "${since:-$(date -u +%s)}" > "$CANDIDATE.new" && mv "$CANDIDATE.new" "$CANDIDATE"

  if [ "$sha" = "$tag" ]; then
    # Released since the failure on record, by hand most likely: what failed
    # is behind it. Only since: release.sh writes .env.release before it
    # waits for the app to be healthy, so a release that failed there names
    # its commit in it as well, and that failure still stands.
    if [ -f "$FAILED" ] && [ "$STACK/.env.release" -nt "$FAILED" ]; then
      rm -f "$FAILED"
      say "pull-release: $sha was released since the failure on record, which no longer stands"
    fi

    remember_run "$number" "$sha"

    if [ -f "$FAILED" ]; then
      quiet failed "pull-release: $(failed_sha) failed and is not tried again; $FAILED says when"
    else
      quiet current "pull-release: nothing new; $sha is running"
    fi
    exit 0
  fi

  if [ "$number" -gt 0 ] && [ "$number" -lt "$(known_run)" ]; then
    quiet older "pull-release: the last successful run, $number for $sha, is older than run $(known_run), whose commit runs here; it is not released over it"
    exit 0
  fi

  if [ "$sha" = "$(failed_sha)" ]; then
    quiet failed "pull-release: $sha failed before and is not tried again; $FAILED says when"
    exit 0
  fi

  # Both images, and the mark the Deploy workflow puts on them once the
  # checks pass. A successful run without it is a run that did not check
  # anything, and is not released.
  code=$(tagged shifter "checked-$sha")
  case $code in
    200) ;;
    404) fail "$sha" "$IMAGES/shifter has no checked-$sha" ;;
    *) unreachable "the registry did not answer for $IMAGES/shifter:checked-$sha (HTTP $code)" ;;
  esac

  code=$(tagged shifter-migrate "$sha")
  case $code in
    200) ;;
    404) fail "$sha" "$IMAGES/shifter-migrate has no $sha" ;;
    *) unreachable "the registry did not answer for $IMAGES/shifter-migrate:$sha (HTTP $code)" ;;
  esac

  # The commit's own compose.prod.yaml and docker/, into a waiting room of
  # its own: the release runs the scripts of the commit it releases, as the
  # Deploy job and scripts/deploy-by-hand.sh do.
  INCOMING=$STACK/.incoming/pull-$sha
  rm -rf "$INCOMING"
  mkdir -p "$INCOMING"
  trap 'rm -rf "$INCOMING"' EXIT

  if ! curl -fsL -m "$TARBALL_LIMIT" -o "$INCOMING/commit.tar.gz" \
       "https://codeload.github.com/$REPO/tar.gz/$sha"; then
    unreachable "$sha could not be fetched from codeload.github.com"
  fi

  # Everything in the archive sits under one directory named for the
  # repository and the commit. Only the two things a release ships are
  # taken out of it. One that cannot be read at all came through broken,
  # most likely, and is asked for again by the next run.
  top=$(tar -tzf "$INCOMING/commit.tar.gz" 2>/dev/null | awk -F/ 'NR == 1 { print $1 }') || top=
  case $top in
    '' | . | .. | -*) unreachable "the archive of $sha from codeload.github.com could not be read" ;;
  esac

  if ! tar -xzf "$INCOMING/commit.tar.gz" -C "$INCOMING" --strip-components=1 \
         "$top/compose.prod.yaml" "$top/docker" 2>/dev/null \
     || [ ! -f "$INCOMING/compose.prod.yaml" ] \
     || [ ! -f "$INCOMING/docker/release.sh" ] \
     || [ ! -f "$INCOMING/docker/make-room.sh" ]; then
    fail "$sha" "the commit has no compose.prod.yaml, docker/release.sh or docker/make-room.sh"
  fi
  rm -f "$INCOMING/commit.tar.gz"

  cd "$STACK"

  # The release lock, on fd 9, as the Deploy job's "Pull and restart" takes
  # it: held from before the files go into the stack until release.sh is
  # done, which finds it already held. A release from a laptop or from
  # Actions that is going on now is waited for, and its commit may well be
  # this one.
  exec 9>>.release.lock
  if ! flock -w 300 9; then
    say "pull-release: another release held $STACK/.release.lock for five minutes; $sha waits for the next run"
    exit 75
  fi

  # What may have changed while this waited: somebody pausing it to release
  # by hand, or releasing this very commit.
  if [ -e "$PAUSED" ]; then
    say "pull-release: paused by $PAUSED while this waited for the release lock; $sha is not released"
    exit 0
  fi

  if [ "$(running)" = "$sha" ]; then
    say "pull-release: $sha was released by somebody else while this waited"
    exit 0
  fi

  say "pull-release: releasing $sha (running: $tag)"

  # Room before anything goes into the stack, as the Deploy job makes it
  # before it ships a file: a box that has none keeps the release it runs,
  # whole, files and all. The commit's own make-room.sh, from the waiting
  # room. Its lines above in the log say why, when it refuses, and so do
  # release.sh's.
  IMAGES=$IMAGES bash "$INCOMING/docker/make-room.sh" </dev/null \
    || fail "$sha" "docker/make-room.sh exited $?"

  # Through tar, so that each file is replaced rather than written through:
  # release.sh's Caddy check expects that, and so does this script, which is
  # among the files and is being run.
  if ! tar -cf - -C "$INCOMING" compose.prod.yaml docker | tar -xf - -C "$STACK"; then
    fail "$sha" "its files could not be put into $STACK"
  fi

  IMAGES=$IMAGES bash docker/release.sh "$sha" </dev/null \
    || fail "$sha" "docker/release.sh exited $?"

  rm -f "$FAILED"
  remember_run "$number" "$sha"
  say "pull-release: $sha is live (was $tag)"
}

# The body is a function and the file ends with its call, so that bash has
# read all of it before running any: the release replaces this very file.
main "$@"
exit 0
