#!/bin/bash
# Says how long each name's certificate still has, and fails when any of them
# has fewer days than asked for.
#
#   certificate-check.sh <days> <name[:port]>...
#
# Caddy renews certificates by itself and tells nobody when it cannot. A probe
# of /health then stays green until the day the certificate runs out and the
# site stops opening — and it runs out for each name separately, because each
# name has a certificate of its own. The Uptime workflow runs this from
# outside; docker/watch.sh asks the same question from the server.
set -uo pipefail

usage() {
  echo "usage: $0 <days> <name[:port]>..." >&2
  exit 64
}

[ "$#" -ge 2 ] || usage

days=$1
shift

case $days in
  '' | *[!0-9]*) usage ;;
esac

# Seconds between two tries at a name that did not answer.
pause=${CERTIFICATE_CHECK_PAUSE:-5}

# A port that never answers must not hold the run for as long as TCP would.
ask() {
  if command -v timeout >/dev/null 2>&1; then
    timeout 20 "$@"
  else
    "$@"
  fi
}

short=0

for site in "$@"; do
  name=${site%:*}
  port=443

  case $site in
    *:*) port=${site##*:} ;;
  esac

  pem=

  for _ in 1 2 3; do
    pem=$(ask openssl s_client -connect "$name:$port" -servername "$name" </dev/null 2>/dev/null \
            | openssl x509 2>/dev/null) || pem=
    [ -z "$pem" ] || break
    sleep "$pause"
  done

  # Not being able to look is not a pass: the answer that matters here is the
  # one nobody would otherwise get.
  if [ -z "$pem" ]; then
    echo "$site: no certificate could be read"
    short=1
    continue
  fi

  ends=$(printf '%s\n' "$pem" | openssl x509 -noout -enddate 2>/dev/null | cut -d= -f2)

  if printf '%s\n' "$pem" | openssl x509 -noout -checkend $(( days * 86400 )) >/dev/null 2>&1; then
    echo "$site: good until $ends"
  else
    echo "$site: runs out within $days days, on $ends"
    short=1
  fi
done

exit "$short"
