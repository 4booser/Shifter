#!/bin/sh
# The headers the proxy adds, read off a live answer: what a browser gets,
# not what the Caddyfile says. Run by the deploy once a release is up, and by
# hand against any address:
#
#   sh scripts/headers-check.sh https://shifter.ink/
#
# Asks up to three times, since a proxy recreated by the release can take a
# moment to answer, and fails when no answer came or the policy is wrong.
set -u

url="${1:?usage: headers-check.sh <url>}"
policy=""

for attempt in 1 2 3; do
  policy=$(curl -sSI --max-time 15 "$url" | tr -d '\r' | grep -i '^permissions-policy:' || true)
  [ -n "$policy" ] && break
  echo "attempt $attempt: no Permissions-Policy from $url"
  [ "$attempt" -lt 3 ] && sleep 10
done

echo "${policy:-no Permissions-Policy}"

# The app's own pages may ask where the person is: the place pin and the
# offer to start a shift on arrival. Nobody else, and nothing else.
case "$policy" in
  *'geolocation=(self)'*) ;;
  *)
    echo "::error::Permissions-Policy must allow geolocation for the site itself, geolocation=(self)"
    exit 1
    ;;
esac

for feature in camera microphone payment; do
  case "$policy" in
    *"$feature=()"*) ;;
    *)
      echo "::error::Permissions-Policy must keep $feature off, $feature=()"
      exit 1
      ;;
  esac
done

echo "headers: as shipped"
