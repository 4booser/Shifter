#!/bin/sh
# Nobody's "today" read off the machine, or off Kyiv's wall for somebody else.
#
# The date in UTC is still yesterday for the first two or three hours of a
# night in Kyiv, and a clock made on the spot is one no test can stop. Both
# slipped in one call at a time: an urgent gig created at one in the morning
# quietly stopped being urgent, and a spreadsheet's shift for today landed as a
# plan. The app's own date and wall clock, AppClock.Today and AppClock.Now, are
# Kyiv's, and for somebody in New York half past midnight there is the evening
# before: a stroke across their tomorrow painted it worked, money and all. A
# person's date and hour come from UserToday, the app's instant from the
# AppClock the container hands out.
#
# What is left is listed below, each with the reason UTC or a clock of its own
# is right there. An entry that no longer matches anything fails the check as
# well, so the list cannot quietly outlive the code it excuses.
#
#   scripts/today-check.sh
set -eu

cd "$(dirname "$0")/.."

PATTERN='DateOnly\.FromDateTime\(DateTime\.(UtcNow|Now)|new ([A-Za-z]+\.)*AppClock\(\)|DateOnly\.FromDateTime\([A-Za-z_.]*[cC]lock\.UtcNow|[cC]lock\.(Today|Now)([^A-Za-z0-9_]|$)'
DIRS='server/src/Application server/src/Api'

# path|text on the line|why. A path of * stands for any file.
allowed() {
  cat <<'EOF'
server/src/Application/Features/Money/RateService.cs|DateOnly.FromDateTime(DateTime.UtcNow)|rates: the bank publishes by its own calendar, not anybody's evening
server/src/Application/Features/Money/MonoRateClient.cs|DateOnly.FromDateTime(DateTime.UtcNow)|rates: the day a bank quote is filed under
server/src/Application/Features/business/Services/PayoutHandler.cs|receivedOn > DateOnly.FromDateTime(DateTime.UtcNow)|rates: the same "no rate yet" line RateService draws
server/src/Application/Features/Gigs/MarketService.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-Months)|a window months wide, where a day either way is nothing
server/src/Application/Features/Gigs/CityCompareService.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-6)|a window months wide, where a day either way is nothing
server/src/Application/Features/Teams/Services/TeamService.cs|DateOnly.FromDateTime(DateTime.UtcNow).AddYears(|a sanity range years wide, not a day anybody lives in
server/src/Application/Features/Import/PhotoImportService.cs|var day = DateOnly.FromDateTime(DateTime.UtcNow.Date);|the day of a daily allowance, which turns over at one moment for everybody
*|clock ?? new AppClock();|a constructor's default for unit tests; the container always passes the app's one clock
*|_today is null ? Task.FromResult(_clock.Today)|the date for unit tests built around fakes; the container always passes UserToday
server/src/Application/Features/Money/PayoutRates.cs|var today = DateOnly.FromDateTime(_clock.UtcNow);|rates: the same "no rate yet" line RateService draws
server/src/Application/Features/Gigs/GigService.cs|var today = DateOnly.FromDateTime(_clock.UtcNow);|whether a taken shift is behind a venue, for a count of them, where a day either way is nothing
server/src/Application/Features/Gigs/GigService.cs|DateOnly earliest = DateOnly.FromDateTime(_clock.UtcNow).AddDays(-1);|a bound a day wide of everybody's today, not anybody's own
server/src/Application/Features/Teams/Services/SwapService.cs|DateOnly earliest = DateOnly.FromDateTime(_clock.UtcNow).AddDays(-1);|which rota shifts are worth asking about a swap: a bound a day wide of everybody's today, each person's own is the swap's to check
server/src/Api/Controllers/BriefController.cs|var ours = DateOnly.FromDateTime(clock.UtcNow);|the reference a person's date is checked against, a day either way
server/src/Application/Features/Teams/Services/PlannerService.cs|var today = _clock.Today;|a team's rota keeps one day for the whole crew, the app's
server/src/Application/Features/Teams/Services/PlannerService.cs|LeaveRules.Over(request, _clock.Today)|a team's leave keeps one day for the whole crew, the app's
server/src/Application/Features/Mail/MonthlyLetterService.cs|FactsAsync(query, user.Id, from, to, clock.Today, ct)|a letter about last month, sent once for everybody once it is over in the app's zone
server/src/Application/Features/Demo/DemoService.cs|DemoWorld.SeedAsync(_db, user, _clock.Today, ct)|a demonstration account made this second has said nowhere yet, so its day is the app's
server/src/Application/Features/Diagnostics/StatusService.cs|var day = _clock.Today;|counts of screens opened across the app, one day for everybody
server/src/Api/Controllers/StatusController.cs|var today = _clock.Today;|counts of screens opened across the app, one day for everybody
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
