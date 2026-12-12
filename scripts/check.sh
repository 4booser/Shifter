#!/bin/sh
# Everything that has to be true before a commit goes anywhere.
#
# This exists because `dotnet test | grep …` succeeds whenever grep finds the
# word it was looking for — including the word "failed" — so chaining a commit
# onto it pushes broken code twice in one evening, which is exactly what
# happened. A script that exits non-zero cannot be talked round.
set -e

cd "$(dirname "$0")/.."

echo "── today"
# A second off and nothing to build: before everything slower. What it
# forbids and what it lets stand, with the reasons, is in the script.
sh scripts/today-check.sh

echo "── server"
dotnet test tests/Shifter.Tests/Shifter.Tests.csproj --nologo --verbosity quiet

# The contract the clients are typed against, read off the compiled server.
# A change to a route or a DTO that skipped `sh scripts/openapi.sh` stops here
# rather than in a client that no longer matches.
echo "── api contract"
sh scripts/openapi.sh --check

# The same application over real HTTP against a real Postgres. Skipped rather
# than failed where there is no database to talk to: a laptop on a train should
# still be able to run everything else, and CI has one either way.
api_skipped=
if pg_isready -h localhost -q 2> /dev/null; then
  echo "── api"
  dotnet test tests/Shifter.Api.Tests/Shifter.Api.Tests.csproj --nologo --verbosity quiet
else
  echo "── api (skipped: no postgres on localhost)"
  api_skipped=1
fi

echo "── web"
cd web
# The types and the hooks linter, as CI runs them: a warning fails it too.
npm run lint
# The weight budget lived only in the deploy pipeline, so a green gate said
# nothing about whether the deploy would go out: two pushes reached main on a
# red budget before anybody noticed production had not moved in a day.
#
# It needs the export to measure, and reading a stale `out/` is worse than not
# checking — the first attempt died on a chunk name from the previous build.
# So the gate builds. That is the minute this check costs, and it buys back a
# day of a deploy that silently did not happen.
npm run build >/dev/null
npm run budget
# TZ=UTC, deliberately: CI runs in UTC and three deploys died on a date test
# that was green in Europe/Kyiv. The gate must fail where CI will fail.
TZ=UTC npm test --silent
# And on a day six weeks from now, as CI does: a spec with a date written into
# it passes until the month turns. See web/tests/setup/clock.ts.
SHIFTER_TEST_DAYS_AHEAD=45 TZ=UTC npm test --silent

# The specs of shared/, once for both clients, with the web's vitest: shared/
# has no packages of its own. The same two clocks as everything else.
echo "── shared"
TZ=UTC npm run test:shared --silent
SHIFTER_TEST_DAYS_AHEAD=45 TZ=UTC npm run test:shared --silent

# The screens are not shot here. Their baselines are Linux-only, rendered on a
# runner, and a laptop draws fonts differently enough to fail every one of
# them; the spec skips itself unless SCREENS=1 for that reason. They are the
# CI job "The screens, looked at", refreshed with the "Refresh the screens"
# workflow when a change to a page is meant.
echo "── screens (CI only: the baselines are rendered on Linux)"

echo "── mobile"
cd ../mobile
npx tsc --noEmit
TZ=UTC npm test --silent
SHIFTER_TEST_DAYS_AHEAD=45 TZ=UTC npm test --silent

# The mock. It ships nothing and has no tests to run — but it is a whole site
# now, and a caption that does not compile is still a caption nobody sees.
# CI runs the same two commands as the job "The mock compiles". --quiet on the
# linter reports errors only: the fast-refresh warnings shadcn's own files
# raise are not worth failing a push over. In a subshell, because the widget
# step below reads paths relative to mobile/, and a `cd` that leaked out of
# here would send it looking for Swift files in the wrong tree.
echo "── design/ui"
(cd ../design/ui && npx tsc -b && npx oxlint --quiet)

# The widget's own arithmetic, where a Swift compiler exists. It is skipped
# rather than failed elsewhere: the widget only ships from a Mac, and a laptop
# without Xcode must still be able to run everything else. CI runs it on a
# macOS runner for every pull request that touches mobile/ (widget.yml).
if command -v swiftc > /dev/null 2>&1; then
  echo "── widget"
  swiftc -O -o "${TMPDIR:-/tmp}/shifter-widget-check" \
    targets/widget/Snapshot.swift tools/widget-check/main.swift
  "${TMPDIR:-/tmp}/shifter-widget-check"
fi

# Said again at the end, where a reader looks: a green gate that never talked
# to a database is a smaller promise. The exit code stays zero, as above.
if [ -n "$api_skipped" ]; then
  echo "── all clear (api skipped)"
else
  echo "── all clear"
fi
