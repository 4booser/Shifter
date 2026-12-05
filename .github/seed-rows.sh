#!/bin/sh
# The rows of a seeded database, counted and compared.
#
#   seed-rows.sh count <database> <file>          every table and its rows, one per line
#   seed-rows.sh compare <before> <after> [table…] fails where a table lost rows,
#                                                   unless it is one of those named
#   seed-rows.sh allowed <migrations> <released>   the tables the migrations new on this
#                                                   branch say they may take rows from
#
# The connection is psql's own: PGHOST, PGUSER, PGPASSWORD from the job.
set -eu

count() {
  psql -d "$1" -v ON_ERROR_STOP=1 -tA <<'SQL' > "$2"
SELECT table_name || ' ' || (xpath('/row/n/text()',
         query_to_xml(format('SELECT count(*) AS n FROM %I.%I', table_schema, table_name), false, true, '')))[1]::text
FROM information_schema.tables
WHERE table_schema = current_schema()
  AND table_type = 'BASE TABLE'
  AND table_name <> '__EFMigrationsHistory'
ORDER BY table_name;
SQL
}

compare() {
  before=$1
  after=$2
  shift 2

  # A table that is gone counts as having no rows left: dropping one is a
  # loss like any other unless a migration said so.
  awk -v allowed=" $* " '
    NR == FNR { had[$1] = $2; next }
    { has[$1] = $2 }
    END {
      lost = 0
      for (table in had) {
        now = (table in has) ? has[table] : 0
        if (now + 0 >= had[table] + 0) continue
        if (index(allowed, " " table " ") > 0) {
          printf "ok %s: %d rows, %d before; a migration on this branch says it may remove rows here\n", table, now, had[table]
          continue
        }
        printf "LOST %s: %d rows, %d before\n", table, now, had[table]
        lost = 1
      }
      exit lost
    }
  ' "$before" "$after"
}

# A migration that removes rows on purpose says so in its Up, on a line of
# its own: «// Rows it may remove: Teams, TelegramLinks». Only the migrations
# this branch adds are read, so what one release was allowed to remove is
# not allowed to the next.
allowed() {
  for migration in "$1"/*.cs; do
    [ -e "$2/$(basename "$migration")" ] && continue
    sed -n 's|^ *// Rows it may remove: *||p' "$migration"
  done | tr ',' '\n' | tr -d ' \r' | sed '/^$/d' | sort -u | tr '\n' ' '
}

case "${1:-}" in
  count) count "$2" "$3" ;;
  compare) shift; compare "$@" ;;
  allowed) allowed "$2" "$3" ;;
  *) echo "usage: seed-rows.sh count|compare|allowed …" >&2; exit 2 ;;
esac
