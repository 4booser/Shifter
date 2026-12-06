#!/usr/bin/env bash
# Shoots the screens (web/e2e/screens.spec.ts) inside Playwright's own image,
# against the server the job already runs on localhost. Any arguments go to
# `playwright test` after the spec, e.g. --update-snapshots=changed.
#
# The baselines are pictures, and a picture is only as stable as the fonts it
# was drawn with. Those used to come from Ubuntu's mirrors through
# `playwright install-deps`, and on 11 November the runners could not reach
# the mirrors for over half an hour: the screens went red on every pull
# request, three were merged that way, and a refresh could not be run at all.
# The image carries Chromium, its libraries and its fonts already, so a run
# needs nothing from apt — and every run draws with exactly the same fonts,
# which a fresh install-deps on a runner image that changes under it never
# promised.
#
# The image's tag is the version of @playwright/test the lockfile installed,
# so the browser in it is the one that version drives, and a Dependabot bump
# of the package moves the image with it. A bump that redraws the pages is a
# refresh of the baselines, as it always was.
#
# Needs: Docker, `npm ci` already run in web/, and the site answering on
# E2E_BASE (http://localhost:5208 unless said otherwise). Host networking, so
# localhost inside the container is the runner's own.
set -euo pipefail

# The container is always Linux, so playwright.config.ts would take any machine
# running this for a runner and write *-linux.png baselines drawn wherever it
# happens to be. Those are a runner's to write.
if [ "$(uname -s)" != Linux ] || [ -z "${CI:-}" ]; then
  echo "screens.sh shoots the Linux baselines and runs only on a CI runner (CI set, Linux)" >&2
  exit 1
fi

cd "$(dirname "$0")/../web"

version=$(node -p "require('@playwright/test/package.json').version")
image="mcr.microsoft.com/playwright:v${version}-noble"

for attempt in 1 2 3; do
  if docker pull --quiet "$image"; then
    break
  fi

  if [ "$attempt" -eq 3 ]; then
    echo "$image would not download in three attempts" >&2
    exit 1
  fi

  echo "pulling $image failed (attempt $attempt of 3); trying again in 30 seconds" >&2
  sleep 30
done

# Root inside the container, as Playwright's own CI instructions run it: the
# image's browsers and caches are laid out for that, and Playwright starts
# Chromium without its sandbox by default. What the run writes is world-readable,
# which is all the steps after it do with it.
repo=$(cd .. && pwd)

exec docker run --rm \
  --network host \
  --ipc host \
  --init \
  --env CI \
  --env SCREENS=1 \
  --env "E2E_BASE=${E2E_BASE:-http://localhost:5208}" \
  --volume "$repo:/repo" \
  --workdir /repo/web \
  "$image" \
  npx playwright test e2e/screens.spec.ts "$@"
