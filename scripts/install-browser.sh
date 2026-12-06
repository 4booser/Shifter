#!/usr/bin/env bash
# Chromium for Playwright, and nothing from apt.
#
# The runner image already carries every library Chromium needs: on a clean
# ubuntu-24.04 runner, --with-deps added nine font packages and nothing else.
# Fonts change how a page is drawn, not whether it works, so the walk-through
# that stands between a commit and production takes the browser alone.
#
# apt goes to Ubuntu's mirrors, and on 11 November runners could not resolve
# them for over half an hour: every browser job sat through seven minutes of
# DNS timeouts and failed. The screens, the one thing that does care about
# fonts, now bring theirs in Playwright's own image (scripts/screens.sh), so
# nothing here reaches for apt any more. The download itself is retried with a
# pause between attempts.
set -euo pipefail

cd "$(dirname "$0")/../web"

for attempt in 1 2 3; do
  if npx playwright install chromium; then
    break
  fi

  if [ "$attempt" -eq 3 ]; then
    echo "Chromium would not download from Playwright in three attempts" >&2
    exit 1
  fi

  echo "downloading Chromium failed (attempt $attempt of 3); trying again in 30 seconds" >&2
  sleep 30
done
