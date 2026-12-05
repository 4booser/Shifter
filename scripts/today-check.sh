#!/bin/sh
# Nobody's "today" read off the machine.
#
# The date in UTC is still yesterday for the first two or three hours of a
# night in Kyiv, and a clock made on the spot is one no test can stop. Both
# slipped in one call at a time: an urgent gig created at one in the morning
# quietly stopped being urgent, and a spreadsheet's shift for today landed as a
# plan. A person's date comes from UserToday, the app's from the AppClock the
# container hands out.
#
# What is left is listed below, each with the reason UTC or a clock of its own
# is right there. An entry that no longer matches anything fails the check as
# well, so the list cannot quietly outlive the code it excuses.
#
#   scripts/today-check.sh
set -eu

cd "$(dirname "$0")/.."

PATTERN='DateOnly\.FromDateTime\(DateTime\.(UtcNow|Now)|new ([A-Za-z]+\.)*AppClock\(\)'
DIRS='server/src/Application server/src/Api'

# path|text on the line|why. A path of * stands for any file.
allowed() {
  cat <<'EOF'
server/src/Application/Features/Money/RateService.cs|DateOnly.FromDateTime(DateTime.UtcNow)|rates: the bank publishes by its own calendar, not anybody's evening
server/src/Application/Features/Money/MonoRateClient.cs|DateOnly.FromDateTime(DateTime.UtcNow)|rates: the day a bank quote is filed under
server/src/Application/Features/business/Services/PayoutHandler.cs|receivedOn > DateOnly.FromDateTime(DateTime.UtcNow)|rates: the same "no rate yet" line RateService draws
server/src/Application/Features/Gigs/MarketService.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-Months)|a window months wide, where a day either way is nothing
server/src/Application/Features/Gigs/CityCompareService.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-6)|a window months wide, where a day either way is nothing
server/src/Application/Features/Teams/Services/TeamHandlers.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddYears(|a sanity range years wide, not a day anybody lives in
server/src/Application/Features/Import/PhotoImportService.cs|DateOnly.FromDateTime(DateTime.UtcNow.Date):yyyyMMdd|the key of a daily allowance, which turns over at one moment for everybody
*|clock ?? new AppClock();|a constructor's default for unit tests; the container always passes the app's one clock
EOF
}

fail=0

# shellcheck disable=SC2086 # the directories are meant to split
found=$(grep -rnE --include='*.cs' "$PATTERN" $DIRS || true)

if [ -n "$found" ]; then
  while IFS= read -r hit; do
    path=${hit%%:*}
    excused=0

    while IFS='|' read -r allowed text _; do
      [ -n "$allowed" ] || continue

      if [ "$allowed" = '*' ] || [ "$allowed" = "$path" ]; then
        case "$hit" in
          *"$text"*) excused=1; break ;;
        esac
      fi
    done <<EOF
$(allowed)
EOF

    if [ "$excused" -eq 0 ]; then
      printf 'today read off the machine: %s\n' "$hit"
      fail=1
    fi
  done <<EOF
$found
EOF
fi

# Every excuse still excuses something.
while IFS='|' read -r allowed text _; do
  [ -n "$allowed" ] || continue

  if [ "$allowed" = '*' ]; then
    # shellcheck disable=SC2086
    grep -rqF --include='*.cs' "$text" $DIRS && continue
  else
    grep -qF "$text" "$allowed" 2> /dev/null && continue
  fi

  printf 'allowed but no longer there: %s | %s\n' "$allowed" "$text"
  fail=1
done <<EOF
$(allowed)
EOF

if [ "$fail" -ne 0 ]; then
  echo "Use UserToday for a person's date, or the AppClock from the container; list a real exception in $0 with its reason."
  exit 1
fi

echo "today: read from one clock"
