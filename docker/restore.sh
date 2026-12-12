#!/usr/bin/env bash
# Loads one night's dump into this box's database — the way back after the
# server that made it is gone.
#
#   bash docker/restore.sh <directory>                     # from /opt/shifter
#   bash docker/restore.sh --overwrite <directory>
#
# <directory> holds shifter.sql.gz as docker/backup.sh writes it: plain SQL
# from pg_dump --no-owner, gzipped. A night from a release older than the one
# that moved the refresh tokens into this database also holds tokens.sql.gz;
# it is not loaded, and everybody signs in once more. Everything around
# this file — what to take from the old box, .env, DNS, the first release —
# is in the README under «Переезд на новый сервер».
#
# It is run once, by hand, over real people's data, by somebody whose site is
# down. So it says what it found and what it is about to do before it does
# it, changes nothing it has not announced, and ends on one line beginning
# «ИТОГ:» with an exit status to match.
#
# The dump is never loaded into the database the application uses. It goes
# into a scratch database beside it, is checked there against what the dump
# file itself says it holds, and only then takes the real name, in one
# transaction. One transaction straight into the live database would have
# covered an SQL error and nothing else: a dump cut short at a row boundary is
# valid SQL, loads without a word and commits, and counting rows after a
# commit is counting too late. This way a load that fails, or one that
# succeeds and does not add up, leaves the box exactly as it was — whatever
# that was: no database, an empty one, the schema a first release has already
# migrated into it, or real rows — and a second run after a failed one starts
# where the first did.
#
# Sessions are in the dump with the people they belong to, under a key, so a
# restore brings back exactly the sessions of the population it restores.
#
# The application is stopped first and stays stopped. Starting it is
# docker/release.sh's job, as on any release: the migrate container goes
# first and applies whatever is newer than the dump, because
# __EFMigrationsHistory came back with the data.
#
# A database that already holds rows is refused unless --overwrite is given.
# With it, the database is dumped to before-restore/<time>/ first, in the
# format this script reads, so the same command puts it back.
#
# Exit status: 0 restored and verified; 1 failed; 2 refused because the
# target holds rows; 3 the dump was rejected; 4 the database was replaced
# and the check after that did not come out; 64 usage; 75 a release holds
# the lock. On anything but 0 and 4 the database is as it was, unless the
# last line says otherwise.
set -euo pipefail

STACK=${STACK:-/opt/shifter}
DB_USER=shifter_user

# Every table is compared; these are the ones printed by name, because they
# are the ones a person recognises. The first five are what restore-drill.sh
# counts; Tokens is the sessions.
KEY_TABLES="Users Days DayShifts Locations Shifts Tokens"

# The name a dump is loaded under before it takes the real one, and the name
# the database it replaces carries between the swap and its removal.
LOADED=(shifter_restore_new)
ASIDE=(shifter_restore_old)

OVERWRITE=0
DUMPS=""

LOG=""
WORK=""
RESULT=""
HELP_ONLY=0
SWAPPED=0
SWAP_UNSURE=0
SCRATCH_MADE=0
STOPPED=""
HELD=0
PEOPLE=0
EXISTING=""
LEFTOVER=""
NAMES=""
SAVED=""

usage() {
  cat <<'EOF'
usage: bash docker/restore.sh [--overwrite] <каталог с дампом>

  <каталог с дампом>   где лежит shifter.sql.gz, как его пишет docker/backup.sh
  --overwrite          залить поверх базы, в которой уже есть строки; текущее
                       содержимое базы сначала сохраняется в
                       before-restore/<время>/

Подробно — README, «Переезд на новый сервер».
EOF
}

# What the operator reads goes to the terminal and, once the stack directory
# is known, to restore.log beside it: a session that dropped mid-run leaves
# behind what it had got to. Neither write may stop the run — a terminal that
# has gone away is exactly when the log is needed.
say() {
  printf '%s\n' "$*" 2>/dev/null || true
  if [ -n "$LOG" ]; then
    printf '%s %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >>"$LOG" 2>/dev/null || true
  fi
}

# fail <exit status> <the verdict, one line>
fail() {
  local code=$1
  shift
  RESULT="$*"
  exit "$code"
}

# reason <captured stderr>: the one line of it worth repeating in a verdict —
# the server's first complaint, failing that the last thing anybody said.
reason() {
  local line
  line=$(grep -m 1 -E 'ERROR|FATAL' "$1" 2>/dev/null) || line=$(tail -n 1 "$1" 2>/dev/null) || true
  printf '%s' "${line:-причина не названа}" | hide_values
}

# What the server quotes back beside an error is somebody's row. The table and
# the line number say where to look; the row itself has no business in a
# terminal that may be pasted into a ticket, or in the log. Four shapes carry
# a value: the line of COPY input, the whole row a constraint turned down, the
# key a unique or foreign key tripped on — matched up to the words after it,
# since a value may hold brackets of its own — and the input a type refused,
# quoted at the end of the error. Names quoted in an error, of an index or a
# table, are what to look for, and stay.
hide_values() {
  sed -E \
    -e 's/^(CONTEXT:  COPY [^,]*, line [0-9]+).*/\1/' \
    -e 's/(Failing row contains ).*/\1(…)./' \
    -e 's/\)=\(.*\) (already exists|is duplicated|is not present|is still referenced|conflicts)/)=(…) \1/' \
    -e 's/=\([^)]*\)/=(…)/g' \
    -e 's/(for type [^:]+|for enum [^:]+|range[^:]*): "[^"]*"$/\1: "…"/'
}

# A path as it has to be typed for the shell to read it back as one word.
quoted() {
  printf '%q' "$1"
}

# ==== Compose, and the database behind it ====

# Every call to the stack goes through here. .env.release appears with the
# first release, and a box being restored has usually not had one: compose
# refuses an --env-file that is not there, and nothing below needs the image
# tag it carries.
compose() {
  if [ -f "$STACK/.env.release" ]; then
    docker compose -f "$STACK/compose.prod.yaml" \
      --env-file "$STACK/.env" --env-file "$STACK/.env.release" "$@"
  else
    docker compose -f "$STACK/compose.prod.yaml" --env-file "$STACK/.env" "$@"
  fi
}

# psql in the database container, as backup.sh and restore-drill.sh reach it.
# ON_ERROR_STOP on every call: without it psql prints an error, carries on and
# exits 0.
db_psql() {
  compose exec -T db psql -X -v ON_ERROR_STOP=1 -U "$DB_USER" "$@"
}

# db_query <database> <one statement>: bare values, one row a line. stdin is
# closed on purpose — a docker exec left holding it would swallow whatever
# this script was being read from.
db_query() {
  db_psql -d "$1" -tA -c "$2" </dev/null
}

# "<schema>.<table> <rows>" for every ordinary table of one database, counted
# rather than estimated. Tables an extension owns are left out: pg_dump leaves
# them out too, so they would never match.
count_rows() {
  db_psql -d "$1" -tA -F ' ' -f - <<'SQL'
SELECT format('SELECT %L, count(*) FROM %I.%I', n.nspname || '.' || c.relname, n.nspname, c.relname)
FROM pg_catalog.pg_class c
JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind = 'r'
  AND n.nspname NOT IN ('pg_catalog', 'information_schema')
  AND n.nspname NOT LIKE 'pg\_%'
  AND NOT EXISTS (
    SELECT 1 FROM pg_catalog.pg_depend d
    WHERE d.classid = 'pg_catalog.pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e')
ORDER BY 1
\gexec
SQL
}

# How many tables a database has, by the definition pg_dump's CREATE TABLE
# lines follow: partitioned parents count, extension members do not.
count_tables() {
  db_query "$1" "SELECT count(*) FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\\_%' AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_depend d WHERE d.classid = 'pg_catalog.pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e')"
}

# Which of the names this script ever gives a database exist right now, one a
# line.
database_names() {
  db_query postgres "SELECT datname FROM pg_database WHERE datname IN ('shifter', 'shifter_restore_new', 'shifter_restore_old') ORDER BY 1"
}

# is_there <name>: whether the last answer kept in NAMES had it.
is_there() {
  printf '%s\n' "$NAMES" | grep -qx "$1"
}

# drop_databases <name>…
drop_databases() {
  local name
  for name in "$@"; do
    db_psql -d postgres -q -c "DROP DATABASE IF EXISTS $name WITH (FORCE)" </dev/null >/dev/null 2>&1 || return 1
  done
}

# Over TCP, not the socket. On a new volume the image first runs a temporary
# server that listens on the socket only, to create the database; ready there
# means "shifter is about to be created", and whoever connects is cut off when
# that server stops.
wait_for_db() {
  local tries=0
  while [ "$tries" -lt 60 ]; do
    if compose exec -T db pg_isready -q -h 127.0.0.1 -U "$DB_USER" -d postgres </dev/null >/dev/null 2>&1; then
      return 0
    fi
    tries=$((tries + 1))
    sleep 2
  done
  return 1
}

# ==== Reading a dump without loading it ====

# The awk program that reads one dump end to end. What it holds is taken from
# the file alone, so the check after loading has something independent to be
# held against: tables by their CREATE TABLE lines, rows by the lines of each
# COPY block (one row a line, since COPY escapes a newline inside a value).
#
# "complete" is pg_dump's own last line. It is the only thing that tells a
# whole dump from one whose pg_dump died while gzip went on to close a
# perfectly valid archive.
write_inspector() {
  cat >"$WORK/inspect.awk" <<'AWK'
BEGIN {
  incopy = 0; history = 0; n = 0; tables = 0; bytes = 0
  custom = 0; header = 0; complete = 0
  from = "-"; last = "-"
}
{ bytes += length($0) + 1 }
NR == 1 && substr($0, 1, 5) == "PGDMP" { custom = 1 }
incopy {
  if ($0 == "\\.") { incopy = 0; next }
  rows[table]++
  if (history) {
    id = $0
    sub(/\t.*/, "", id)
    if (last == "-" || (id "") > (last "")) last = id
  }
  next
}
NR <= 5 && $0 == "-- PostgreSQL database dump" { header = 1 }
/^COPY .* FROM stdin;$/ {
  table = $2
  gsub(/"/, "", table)
  if (!(table in rows)) { order[++n] = table; rows[table] = 0 }
  history = (table ~ /\.__EFMigrationsHistory$/)
  incopy = 1
  complete = 0
  next
}
/^CREATE TABLE / { tables++ }
/^-- Dumped from database version / { from = $6 }
$0 == "-- PostgreSQL database dump complete" { complete = 1; next }
complete && $0 != "" && $0 != "--" && substr($0, 1, 12) != "\\unrestrict " { complete = 0 }
END {
  total = 0
  for (i = 1; i <= n; i++) {
    print order[i], rows[order[i]] > rowsfile
    if (order[i] !~ /\.__EFMigrationsHistory$/) total += rows[order[i]]
  }
  print "custom", custom
  print "header", header
  print "complete", (complete && !incopy) ? 1 : 0
  print "tables", tables
  print "rows", total
  print "from", from
  print "last_migration", last
  # Not print: past two gigabytes some awks write a number as 3.2e+09.
  printf "bytes %.0f\n", bytes
}
AWK
}

# fact <name> <key>: one value out of what the inspector wrote for <name>.
fact() {
  awk -v key="$2" '$1 == key { print $2 }' "$WORK/$1.facts"
}

# rows_in <rows file> <table>: the count for public.<table>, or "-" when the
# file has no such table.
rows_in() {
  awk -v table="public.$2" '$1 == table { print $2; found = 1 } END { if (!found) print "-" }' "$1"
}

# Rows outside the migrations ledger: what makes a database somebody's.
rows_total() {
  awk '$1 !~ /\.__EFMigrationsHistory$/ { total += $2 } END { print total + 0 }' "$1"
}

# row_differences <counts a dump file gives> <counts a database gives>: a line
# for every table the two disagree about, nothing when they agree.
row_differences() {
  awk '
    FILENAME == ARGV[1] { want[$1] = $2; next }
    { have[$1] = $2 }
    END {
      for (table in want) {
        if (!(table in have)) printf "%s: в дампе %d, в базе таблицы нет\n", table, want[table]
        else if (want[table] != have[table]) printf "%s: в дампе %d, в базе %d\n", table, want[table], have[table]
      }
      for (table in have) if (!(table in want)) printf "%s: в базе есть, в дампе нет\n", table
    }' "$1" "$2"
}

human_size() {
  awk -v bytes="$1" 'BEGIN {
    if (bytes >= 1073741824) printf "%.1f ГБ", bytes / 1073741824
    else if (bytes >= 1048576) printf "%.1f МБ", bytes / 1048576
    else if (bytes >= 1024) printf "%.0f КБ", bytes / 1024
    else printf "%d Б", bytes
  }'
}

# inspect_file <name> <path>: reads the dump at <path> into $WORK/<name>.facts
# and $WORK/<name>.rows. Returns non-zero with the reason in $WHY when the
# file is not a whole plain-SQL dump.
WHY=""
inspect_file() {
  local name=$1 file=$2
  if [ ! -f "$file" ]; then
    WHY="файла нет"
    return 1
  fi
  if [ ! -s "$file" ]; then
    WHY="файл пуст (0 байт)"
    return 1
  fi
  if ! gzip -t "$file" 2>/dev/null; then
    WHY="архив обрезан или повреждён (gzip -t его не принимает)"
    return 1
  fi
  : >"$WORK/$name.rows"
  if ! gzip -dc "$file" | LC_ALL=C awk -v rowsfile="$WORK/$name.rows" -f "$WORK/inspect.awk" >"$WORK/$name.facts"; then
    WHY="файл не удалось прочитать"
    return 1
  fi
  if [ "$(fact "$name" custom)" = 1 ]; then
    WHY="это дамп в custom-формате pg_dump, а нужен обычный SQL, как пишет docker/backup.sh"
    return 1
  fi
  if [ "$(fact "$name" header)" != 1 ]; then
    WHY="это не дамп pg_dump: в начале нет строки «-- PostgreSQL database dump»"
    return 1
  fi
  if [ "$(fact "$name" complete)" != 1 ]; then
    WHY="дамп обрывается раньше конца: в нём нет завершающей строки «-- PostgreSQL database dump complete». Так выглядит дамп, во время которого pg_dump упал или кончилось место"
    return 1
  fi
  return 0
}

# reject_dump <reason>
reject_dump() {
  fail 3 "НЕ ВОССТАНОВЛЕНО: $DUMPS/shifter.sql.gz не годится — $1. Возьмите каталог предыдущей ночи. База shifter не изменена."
}

check_dump() {
  local db=$1
  inspect_file "$db" "$DUMPS/$db.sql.gz" || reject_dump "$WHY"

  if [ "$(rows_in "$WORK/$db.rows" __EFMigrationsHistory)" = "-" ] || [ "$(fact "$db" last_migration)" = "-" ]; then
    reject_dump "в дампе нет таблицы __EFMigrationsHistory со строками, то есть это не база приложения"
  fi

  # Recognised by the table only it has. A tokens.sql.gz of an older release
  # under this name, for one, has sessions and no people.
  if [ "$(rows_in "$WORK/$db.rows" Users)" = "-" ]; then
    reject_dump "в дампе нет таблицы \"Users\": это не база $db"
  fi

  # A dump of a database nobody had registered in restores perfectly and is
  # the empty site this script exists to prevent — most likely the new box's
  # own first nightly dump, taken before anything was restored.
  if [ "$(rows_in "$WORK/$db.rows" Users)" = 0 ]; then
    reject_dump "в дампе нет ни одного пользователя (\"Users\": 0 строк), это дамп пустой базы"
  fi
}

describe_dump() {
  local db=$1 file="$DUMPS/$1.sql.gz" table rows line="" seconds
  seconds=$(($(date +%s) - $(date -r "$file" +%s)))
  say "  $db.sql.gz — $(human_size "$(wc -c <"$file" | tr -d ' ')") ($(human_size "$(fact "$db" bytes)") после распаковки), файл от $(date -u -r "$file" '+%Y-%m-%d %H:%M UTC') ($((seconds / 86400)) д $((seconds % 86400 / 3600)) ч назад), снят с PostgreSQL $(fact "$db" from)"
  for table in $KEY_TABLES; do
    rows=$(rows_in "$WORK/$db.rows" "$table")
    if [ "$rows" != "-" ]; then line="$line, $table $rows"; fi
  done
  say "      таблиц $(fact "$db" tables), строк $(fact "$db" rows)$line"
  say "      последняя миграция в дампе: $(fact "$db" last_migration)"
}

# ==== What is on the box now ====

# Counts every table of the database into $WORK/target.shifter.rows and sets
# HELD, the rows that are somebody's, and PEOPLE, how many of them are users.
measure_target() {
  if printf '%s\n' "$EXISTING" | grep -qx shifter; then
    count_rows shifter >"$WORK/target.shifter.rows" 2>"$WORK/err" \
      || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось посчитать строки в базе shifter: $(reason "$WORK/err"). База shifter не изменена."
  else
    : >"$WORK/target.shifter.rows"
  fi
  HELD=$(rows_total "$WORK/target.shifter.rows")
  PEOPLE=$(rows_in "$WORK/target.shifter.rows" Users)
  if [ "$PEOPLE" = "-" ]; then PEOPLE=0; fi
}

# One line about a database, from what measure_target counted.
describe_target() {
  local db=$1 tables total line="" table rows
  if ! printf '%s\n' "$EXISTING" | grep -qx "$db"; then
    say "  база $db: её нет — будет создана"
    return 0
  fi
  tables=$(count_tables "$db") \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось прочитать список таблиц базы $db. База shifter не изменена."
  total=$(rows_total "$WORK/target.$db.rows")
  if [ "$tables" = 0 ]; then
    say "  база $db: пустая, таблиц нет"
  elif [ "$total" = 0 ]; then
    say "  база $db: таблиц $tables, строк нет — схему создал migrate, людей в ней не было"
  else
    for table in $KEY_TABLES; do
      rows=$(rows_in "$WORK/target.$db.rows" "$table")
      if [ "$rows" != "-" ]; then line="$line, $table $rows"; fi
    done
    say "  база $db: таблиц $tables, строк $total$line"
  fi
}

# ==== Loading, checking, swapping ====

# The current contents of the database, as backup.sh would have written
# them, taken after the application has stopped so nothing is written behind
# the dump's back. Checked the way an incoming dump is, and then table by
# table against the database it was taken from: an undo that cannot be loaded,
# or that is short of a table, is not an undo.
save_current() {
  local db=shifter differences saved="$STACK/before-restore/$STAMP"
  mkdir -p "$saved"
  # Written under a name nobody would take for a whole copy, and given the
  # real one only once it has been checked: a run cut off here leaves a
  # .partial behind, not something that looks like a backup.
  if ! compose exec -T db pg_dump -U "$DB_USER" --no-owner "$db" </dev/null 2>"$WORK/err" | gzip >"$saved/$db.sql.gz.partial"; then
    rm -f "$saved/$db.sql.gz.partial"
    fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось сохранить текущую базу $db перед перезаписью: $(reason "$WORK/err"). База shifter не изменена."
  fi
  inspect_file "saved.$db" "$saved/$db.sql.gz.partial" \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: сохранённая копия текущей базы $db не проходит проверку ($WHY), перезаписывать без неё нельзя. База shifter не изменена."
  differences=$(row_differences "$WORK/saved.$db.rows" "$WORK/target.$db.rows")
  if [ -n "$differences" ]; then
    say "  сохранённая копия базы $db расходится с самой базой:"
    while IFS= read -r line; do say "    $line"; done <<<"$differences"
    fail 1 "НЕ ВОССТАНОВЛЕНО: сохранённая копия базы $db не совпала с самой базой — в неё кто-то пишет, хотя приложение остановлено. База shifter не изменена."
  fi
  mv "$saved/$db.sql.gz.partial" "$saved/$db.sql.gz"
  say "  $saved/$db.sql.gz — $(human_size "$(wc -c <"$saved/$db.sql.gz" | tr -d ' ')"), строк $(rows_total "$WORK/saved.$db.rows")"
  SAVED=$saved
}

load_dump() {
  local db=$1 scratch="$1_restore_new"
  db_psql -d postgres -q -c "CREATE DATABASE $scratch TEMPLATE template0" </dev/null 2>"$WORK/err" \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось создать временную базу $scratch: $(reason "$WORK/err"). База shifter не изменена."

  # One transaction, stopping at the first error: either everything in the
  # file is in the scratch database or nothing is. -f - rather than a bare
  # stdin, because psql honours --single-transaction only for -f and -c.
  # gzip's own words are kept apart: once psql has stopped, all it has to say
  # is that nobody is reading.
  if ! gzip -dc "$DUMPS/$db.sql.gz" 2>"$WORK/gzip.err" \
      | db_psql -d "$scratch" -q --single-transaction -f - >/dev/null 2>"$WORK/err"; then
    if [ ! -s "$WORK/err" ]; then cp "$WORK/gzip.err" "$WORK/err"; fi
    say ""
    say "Заливка $db.sql.gz остановилась на первой ошибке:"
    while IFS= read -r line; do say "    $line"; done < <(tail -n 12 "$WORK/err" | hide_values)
    fail 1 "НЕ ВОССТАНОВЛЕНО: $db.sql.gz не залился — $(reason "$WORK/err"). База shifter не изменена."
  fi
  if [ -s "$WORK/err" ]; then
    say "  сообщения сервера при заливке $db.sql.gz:"
    while IFS= read -r line; do say "    $line"; done < <(head -n 12 "$WORK/err" | hide_values)
  fi
}

# Holds the scratch database against the dump it was loaded from: as many
# tables, the migrations ledger present, and the same number of rows in every
# single table.
verify_loaded() {
  local db=$1 scratch="$1_restore_new" tables wanted differences table loaded
  count_rows "$scratch" >"$WORK/$db.loaded" 2>"$WORK/err" \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось посчитать строки в залитой копии $db: $(reason "$WORK/err"). База shifter не изменена."
  tables=$(count_tables "$scratch") \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось прочитать список таблиц залитой копии $db. База shifter не изменена."
  differences=$(row_differences "$WORK/$db.rows" "$WORK/$db.loaded")

  say "  $db:"
  say "      таблиц: в дампе $(fact "$db" tables), залито $tables"
  for table in __EFMigrationsHistory $KEY_TABLES; do
    wanted=$(rows_in "$WORK/$db.rows" "$table")
    [ "$wanted" != "-" ] || continue
    loaded=$(rows_in "$WORK/$db.loaded" "$table")
    say "      $table: в дампе $wanted, залито $loaded"
  done
  say "      всего строк: в дампе $(fact "$db" rows), залито $(rows_total "$WORK/$db.loaded")"

  if [ "$tables" != "$(fact "$db" tables)" ]; then
    fail 1 "НЕ ВОССТАНОВЛЕНО: сверка не сошлась — в дампе $db таблиц $(fact "$db" tables), залилось $tables. База shifter не изменена."
  fi
  if [ -n "$differences" ]; then
    say "      расхождения:"
    while IFS= read -r line; do say "        $line"; done <<<"$differences"
    fail 1 "НЕ ВОССТАНОВЛЕНО: сверка не сошлась — число строк в залитой копии $db не совпало с дампом. База shifter не изменена."
  fi
  loaded=$(rows_in "$WORK/$db.loaded" __EFMigrationsHistory)
  if [ "$loaded" = "-" ] || [ "$loaded" = 0 ]; then
    fail 1 "НЕ ВОССТАНОВЛЕНО: сверка не сошлась — в залитой копии $db нет __EFMigrationsHistory. База shifter не изменена."
  fi
}

# The database takes its real name in one transaction with the old one going
# aside, so there is no moment at which there is no shifter, or two. The old
# one is renamed aside rather than dropped — DROP DATABASE cannot run in a
# transaction, and a failure between a drop and a rename would leave no
# database at all. Anything still connected is disconnected first: with the
# application stopped that is only somebody's forgotten psql, and a rename
# refuses a database that has a session in it.
swap_in() {
  local left
  # From here to the end nothing interrupts. The swap is a moment's work, and
  # a run stopped inside it could not say truthfully which database it left
  # behind; after it there is only tidying and telling, which is better
  # finished than cut short.
  trap '' INT TERM HUP
  {
    printf '%s\n' "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN ('shifter', 'shifter_restore_new') AND pid <> pg_backend_pid();"
    printf '%s\n' "BEGIN;"
    if printf '%s\n' "$EXISTING" | grep -qx shifter; then
      printf '%s\n' "ALTER DATABASE shifter RENAME TO shifter_restore_old;"
    fi
    printf '%s\n' "ALTER DATABASE shifter_restore_new RENAME TO shifter;"
    printf '%s\n' "COMMIT;"
  } | db_psql -d postgres -q -f - >/dev/null 2>"$WORK/err" || true

  # The server is asked what happened rather than psql's exit status believed:
  # a connection lost on the way back from COMMIT reports a failure for a swap
  # that took place. The transaction leaves the scratch name or it does not.
  left=$(db_query postgres "SELECT count(*) FROM pg_database WHERE datname = 'shifter_restore_new'" 2>/dev/null) || left=""
  case "$left" in
    0) SWAPPED=1 ;;
    1) fail 1 "НЕ ВОССТАНОВЛЕНО: подмена базы не прошла — $(reason "$WORK/err"). Транзакция отменена, база shifter не изменена." ;;
    *)
      SWAP_UNSURE=1
      fail 1 "СОСТОЯНИЕ НЕИЗВЕСТНО: база перестала отвечать в момент подмены, и узнать, прошла ли она, не удалось. Приложение не запускайте. Запустите этот же скрипт ещё раз: он покажет, что сейчас лежит в базе, и либо довосстановит, либо откажется трогать уже восстановленное."
      ;;
  esac
}

# ==== The last line, whatever happened ====

# shellcheck disable=SC2329  # reached through the EXIT trap below
finish() {
  local code=$? envs="--env-file .env"
  # Nothing interrupts the cleaning up and the last line.
  trap - EXIT
  trap '' INT TERM HUP
  if [ "$HELP_ONLY" = 1 ]; then exit "$code"; fi

  # A failed run takes its scratch database with it. The real one was never
  # touched, so this is all the cleaning up there is.
  if [ "$SWAPPED" = 0 ] && [ "$SCRATCH_MADE" = 1 ]; then
    drop_databases "${LOADED[@]}" || say "ВНИМАНИЕ: не удалось убрать временные базы; следующий запуск уберёт их сам."
  fi
  if [ -n "$WORK" ]; then rm -rf "$WORK"; fi

  if [ -z "$RESULT" ]; then
    if [ "$code" -eq 0 ]; then code=1; fi
    if [ "$SWAPPED" = 1 ]; then
      RESULT="ПРЕРВАНО ПОСЛЕ ПОДМЕНЫ (код $code): база shifter уже заменена содержимым дампа, но запуск не дошёл до конца — смотрите вывод выше."
    else
      RESULT="НЕ ВОССТАНОВЛЕНО: запуск прерван (код $code), смотрите вывод выше. База shifter не изменена."
    fi
  fi

  # The way back is offered only while the database is known to be the one
  # the application was stopped over.
  if [ "$code" -ne 0 ] && [ -n "$STOPPED" ] && [ "$SWAPPED" = 0 ] && [ "$SWAP_UNSURE" = 0 ]; then
    if [ -f "$STACK/.env.release" ]; then envs="$envs --env-file .env.release"; fi
    say ""
    say "Приложение остановлено этим запуском и оставлено остановленным. Вернуть как было:"
    say "  cd $(quoted "$STACK") && docker compose -f compose.prod.yaml $envs start $STOPPED"
  fi
  say ""
  say "ИТОГ: $RESULT"
  exit "$code"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP
# A reader that has gone away — an ssh session without a terminal dropping, a
# pipe into something that was closed — would otherwise kill the run at its
# next line of output, wherever that happened to be. The lines still reach
# restore.log.
trap '' PIPE

# ==== Arguments ====

while [ "$#" -gt 0 ]; do
  case "$1" in
    --overwrite) OVERWRITE=1 ;;
    -h | --help)
      HELP_ONLY=1
      usage
      exit 0
      ;;
    -*)
      usage >&2
      fail 64 "НЕ ВОССТАНОВЛЕНО: неизвестный ключ $1. Ничего не изменено."
      ;;
    *)
      if [ -n "$DUMPS" ]; then
        usage >&2
        fail 64 "НЕ ВОССТАНОВЛЕНО: каталог с дампом должен быть один. Ничего не изменено."
      fi
      DUMPS=$1
      ;;
  esac
  shift
done

if [ -z "$DUMPS" ]; then
  usage >&2
  fail 64 "НЕ ВОССТАНОВЛЕНО: не указан каталог с дампом. Ничего не изменено."
fi
if [ ! -d "$DUMPS" ]; then
  fail 64 "НЕ ВОССТАНОВЛЕНО: $DUMPS — не каталог. Нужен каталог, в котором лежит shifter.sql.gz. Ничего не изменено."
fi
DUMPS=$(CDPATH='' cd -- "$DUMPS" >/dev/null && pwd -P)

# ==== The stack this is being run on ====

for tool in docker gzip awk flock; do
  command -v "$tool" >/dev/null 2>&1 \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: на этой машине нет команды $tool. Ничего не изменено."
done
for needed in compose.prod.yaml .env; do
  [ -f "$STACK/$needed" ] \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: в $STACK нет $needed — сначала положите туда compose.prod.yaml, docker/ и .env (README, «Переезд на новый сервер»). Ничего не изменено."
done

# The lock, the log and the saved copies are created here as whoever runs
# this. Run as root on a stack the deploy user owns, they would be root's, and
# the next release — which opens the same lock file for writing — would fail
# on it.
OWNER=$(stat -c %U "$STACK" 2>/dev/null || stat -f %Su "$STACK")
if [ "$OWNER" != "$(id -un)" ]; then
  fail 1 "НЕ ВОССТАНОВЛЕНО: $STACK принадлежит пользователю $OWNER, а запуск идёт от $(id -un). Запустите от $OWNER — иначе файл блокировки станет чужим и следующий выкат на нём упадёт. Ничего не изменено."
fi

# Dumps hold everybody's data, and so does anything written here.
umask 077
LOG="$STACK/restore.log"
STAMP=$(date -u +%Y-%m-%dT%H%M%SZ)
WORK=$(mktemp -d "${TMPDIR:-/tmp}/shifter-restore.XXXXXX")
write_inspector

say "== Восстановление базы Shifter из дампа, $(date -u '+%Y-%m-%d %H:%M UTC') =="
say ""

# ==== The dumps: read before anything on the box is asked or touched ====

check_dump shifter

say "Каталог с дампом: $DUMPS"
describe_dump shifter
# A night of a release from before the sessions moved into shifter. Its
# sessions are not carried over: the one database they would go to is this
# one, and the release that reads them from here makes everybody sign in once
# anyway.
if [ -f "$DUMPS/tokens.sql.gz" ]; then
  say "  tokens.sql.gz рядом не восстанавливается: сессии теперь хранятся в shifter, а в дампе их нет — все войдут заново один раз"
fi
say ""

# ==== The box ====

# The lock every release takes, so a deploy cannot start the application in
# the middle of this. Not waited for: a release in progress is a reason to
# stop and look, not to queue behind it.
exec 9>>"$STACK/.release.lock"
if ! flock -n 9; then
  fail 75 "НЕ ВОССТАНОВЛЕНО: на этой машине сейчас идёт выкат (занят $STACK/.release.lock). Дождитесь его конца и запустите снова. База shifter не изменена."
fi

RUNNING=$(compose ps --format '{{.Service}} {{.Status}}' </dev/null 2>"$WORK/err") \
  || fail 1 "НЕ ВОССТАНОВЛЕНО: docker compose не отвечает — $(reason "$WORK/err"). База shifter не изменена."

say "Сервер: $STACK, свободно на диске $(df -Ph "$STACK" | awk 'NR == 2 { print $4 }')"

if ! printf '%s\n' "$RUNNING" | grep -q '^db '; then
  say "  контейнер базы не запущен — запускаю только его (docker compose up -d db)"
  compose up -d db </dev/null \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: контейнер базы не запустился, смотрите сообщение docker выше. База shifter не изменена."
fi
wait_for_db \
  || fail 1 "НЕ ВОССТАНОВЛЕНО: база не начала принимать соединения за две минуты (docker compose -f compose.prod.yaml logs db). База shifter не изменена."

SERVER=$(db_query postgres "SHOW server_version" 2>"$WORK/err") \
  || fail 1 "НЕ ВОССТАНОВЛЕНО: база не отвечает на запрос — $(reason "$WORK/err"). База shifter не изменена."
SERVER_MAJOR=$(($(db_query postgres "SHOW server_version_num") / 10000))
NAMES=$(database_names 2>"$WORK/err") \
  || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось прочитать список баз — $(reason "$WORK/err"). База shifter не изменена."
EXISTING=$(printf '%s\n' "$NAMES" | grep -x shifter || true)
LEFTOVER=$(printf '%s\n' "$NAMES" | grep -E '_restore_(new|old)$' || true)

say "  PostgreSQL $SERVER"
APP=""
for service in shifter migrate; do
  if printf '%s\n' "$RUNNING" | grep -q "^$service "; then APP="$APP $service"; fi
done
APP=${APP# }
if [ -n "$APP" ]; then
  say "  приложение: работает ($APP)"
else
  say "  приложение: остановлено"
fi
measure_target
describe_target shifter
if [ -n "$LEFTOVER" ]; then
  say "  временные базы прошлого запуска: $(printf '%s\n' "$LEFTOVER" | paste -sd ' ' -)"
fi
say ""

# A database renamed aside with nothing under its real name may be the only
# copy of it there is. The swap renames both ways in one transaction, so this
# script never leaves it so; somebody's hand did, and it is theirs to look at.
if is_there shifter_restore_old && ! is_there shifter; then
  fail 1 "НЕ ВОССТАНОВЛЕНО: базы shifter нет, а shifter_restore_old есть — возможно, это единственная копия прежней базы, и убирать её молча нельзя. Посмотрите, что в ней; если она нужна — верните ей имя (ALTER DATABASE shifter_restore_old RENAME TO shifter), если нет — удалите, и запустите снова. Ничего не изменено."
fi

# A dump loads into the version it came from or a newer one. Into an older
# one it stops on the first setting that version has never heard of, which
# reads like a broken dump and is not.
DUMP_MAJOR=$(fact shifter from)
DUMP_MAJOR=${DUMP_MAJOR%%[!0-9]*}
if [ -n "$DUMP_MAJOR" ] && [ "$DUMP_MAJOR" -gt "$SERVER_MAJOR" ]; then
  fail 3 "НЕ ВОССТАНОВЛЕНО: shifter.sql.gz снят с PostgreSQL $(fact shifter from), а на этой машине $SERVER — старше. Дамп заливается только в ту же или более новую версию: поднимите образ postgres в compose.prod.yaml. База shifter не изменена."
fi

# ==== Rows already here ====

if [ "$HELD" -gt 0 ] && [ "$OVERWRITE" = 0 ]; then
  say "В базе уже есть строки, а без --overwrite этот скрипт такое не трогает."
  say "  shifter, непустые таблицы:"
  while IFS= read -r line; do say "    $line"; done < <(awk '
    $2 > 0 && $1 !~ /\.__EFMigrationsHistory$/ {
      if (++shown <= 15) printf "%s — %d\n", $1, $2; else more++
    }
    END { if (more) printf "… и ещё таблиц: %d\n", more }' "$WORK/target.shifter.rows")
  if is_there shifter_restore_old && ! is_there shifter_restore_new; then
    # A swap went through and the run did not live to tidy up after it: the
    # database went away at that moment, or the session did.
    say "  Рядом лежит shifter_restore_old без shifter_restore_new: прошлый запуск успел подменить базу, и то, что сейчас в shifter, залито из дампа."
    say "  Если дамп тот же, второй раз заливать не нужно — переходите к выкату."
  elif [ -f "$LOG" ] && grep -Eq 'ИТОГ: (ВОССТАНОВЛЕНО|ПОДМЕНА ВЫПОЛНЕНА|ПРЕРВАНО ПОСЛЕ ПОДМЕНЫ)' "$LOG"; then
    # The likeliest way to get here: the session dropped after the swap, or
    # the command was simply run twice.
    say "  Похоже, восстановление на этой машине уже прошло. Последняя запись о нём в $LOG:"
    say "    $(grep -E 'ИТОГ: (ВОССТАНОВЛЕНО|ПОДМЕНА ВЫПОЛНЕНА|ПРЕРВАНО ПОСЛЕ ПОДМЕНЫ)' "$LOG" | tail -n 1)"
    say "  Если это оно, второй раз заливать не нужно — переходите к выкату."
  elif [ "$PEOPLE" = 0 ]; then
    say "  Таблица \"Users\" пуста: людей в этой базе нет, строки служебные — их оставило приложение, успевшее запуститься."
  else
    say "  В таблице \"Users\" строк: $PEOPLE. На этом сервере уже есть люди, и перезапись сотрёт всё, что они ввели."
  fi
  say "  Если заливать всё равно нужно: bash docker/restore.sh --overwrite $(quoted "$DUMPS")"
  say "  Текущее содержимое базы при этом сначала сохраняется в $STACK/before-restore/."
  fail 2 "ОТКАЗ: в базе на этом сервере уже есть строки ($HELD, из них пользователей $PEOPLE). Ничего не изменено."
fi

# ==== The plan, out loud ====

say "Что будет сделано:"
STEP=1
if [ -n "$APP" ]; then
  say "  $STEP. остановлю приложение ($APP) — оно останется остановленным"
  STEP=$((STEP + 1))
fi
if [ "$HELD" -gt 0 ]; then
  say "  $STEP. сохраню текущее содержимое базы в $STACK/before-restore/$STAMP/"
  STEP=$((STEP + 1))
fi
if [ -n "$LEFTOVER" ]; then
  say "  $STEP. уберу временные базы прошлого запуска ($(printf '%s\n' "$LEFTOVER" | paste -sd ' ' -)) — в них нет ничего, чего нет в дампе или в before-restore/"
  STEP=$((STEP + 1))
fi
say "  $STEP. залью дамп во временную базу — одной транзакцией, до первой ошибки"
STEP=$((STEP + 1))
say "  $STEP. сверю число таблиц и строк в каждой таблице с тем, что записано в дампе"
STEP=$((STEP + 1))
if [ "$HELD" -gt 0 ]; then
  say "  $STEP. заменю базу shifter залитой — ПРЕЖНЕЕ СОДЕРЖИМОЕ (строк: $HELD) БУДЕТ СТЁРТО"
else
  say "  $STEP. заменю базу shifter залитой"
fi
say "  Приложение не запускаю: его поднимает выкат, он же накатит миграции новее дампа."
say ""

# ==== From here on things change ====

if [ -n "$APP" ]; then
  say "Останавливаю приложение…"
  # shellcheck disable=SC2086  # a list of service names, split on purpose
  compose stop $APP </dev/null \
    || fail 1 "НЕ ВОССТАНОВЛЕНО: приложение не остановилось, смотрите сообщение docker выше. База shifter не изменена."
  STOPPED=$APP

  # The counts above were taken while the application was still answering
  # requests. Taken again now that nothing can write, they are the ones the
  # refusal and the saved copy go by: somebody who registered in those few
  # seconds is somebody.
  COUNTED=$HELD
  measure_target
  if [ "$HELD" != "$COUNTED" ]; then
    say "  пока приложение останавливалось, строк в базе стало $HELD (было $COUNTED)"
  fi
  if [ "$HELD" -gt 0 ] && [ "$OVERWRITE" = 0 ]; then
    fail 2 "ОТКАЗ: пока приложение останавливалось, в базе появились строки ($HELD, из них пользователей $PEOPLE). База shifter не изменена."
  fi
fi

# Whatever an interrupted run left behind. Safe to drop unseen: a scratch
# copy is never the only copy, and an "old" one was saved to disk before it
# was renamed aside.
SCRATCH_MADE=1
drop_databases "${LOADED[@]}" "${ASIDE[@]}" \
  || fail 1 "НЕ ВОССТАНОВЛЕНО: не удалось убрать временные базы прошлого запуска. База shifter не изменена."

if [ "$HELD" -gt 0 ]; then
  say "Сохраняю текущее содержимое…"
  save_current
fi

say "Заливаю…"
load_dump shifter

say "Сверяю с дампом:"
verify_loaded shifter

say "Подменяю базу…"
swap_in

# ==== Done; what is left is tidying and telling ====

WARNINGS=""
for db in "${ASIDE[@]}"; do
  drop_databases "$db" || WARNINGS="$WARNINGS $db"
done

# The names the application connects to, asked once more now that they point
# at the restored data.
LIVE=$(db_query shifter 'SELECT count(*) FROM "Users"' 2>/dev/null || echo "?")
if [ "$LIVE" != "$(rows_in "$WORK/shifter.rows" Users)" ]; then
  fail 4 "ПОДМЕНА ВЫПОЛНЕНА, НО ПРОВЕРКА ПОСЛЕ НЕЁ НЕ СОШЛАСЬ: в базе shifter \"Users\" — $LIVE, в дампе — $(rows_in "$WORK/shifter.rows" Users). Приложение не запускайте, разберитесь по выводу выше."
fi

say ""
say "Готово. База shifter теперь из $DUMPS."
if [ -n "$SAVED" ]; then
  say "Прежнее содержимое лежит в $SAVED."
  if [ "$PEOPLE" -gt 0 ]; then
    say "  Вернуть его: bash docker/restore.sh --overwrite $(quoted "$SAVED")"
  fi
  say "  Когда убедитесь, что оно не нужно, удалите каталог: в нём чужие данные."
fi
if [ -n "$WARNINGS" ]; then
  say "ВНИМАНИЕ: не удалось удалить служебные базы:$WARNINGS. Данным это не мешает; удалить руками:"
  for db in $WARNINGS; do
    say "  cd $(quoted "$STACK") && docker compose -f compose.prod.yaml exec -T db psql -U $DB_USER -d postgres -c 'DROP DATABASE $db WITH (FORCE)'"
  done
fi
if [ "$PEOPLE" -gt 0 ]; then
  # Access tokens are signed, not stored: one issued before the stop is good
  # for fifteen more minutes and names its owner by number, and that number
  # now belongs to somebody else.
  say ""
  say "ВАЖНО: в стёртой базе были пользователи ($PEOPLE). Выданные им access-токены живут 15 минут и"
  say "  узнают человека по номеру, а номера теперь принадлежат людям из дампа. До запуска приложения:"
  say "  либо смените SHIFTER_JWT_KEY в $STACK/.env (все войдут заново),"
  SAFE_AT=$(($(date +%s) + 960))
  # GNU date first, then the BSD spelling of the same thing.
  say "  либо не запускайте приложение раньше $(date -u -d "@$SAFE_AT" '+%H:%M UTC' 2>/dev/null || date -u -r "$SAFE_AT" '+%H:%M UTC')."
fi
say ""
say "Дальше — выкат (README, «Переезд на новый сервер»): он запустит migrate, тот накатит"
say "  миграции новее дампа, и только потом поднимется приложение."

SUMMARY="shifter — таблиц $(fact shifter tables), строк $(fact shifter rows), пользователей $(rows_in "$WORK/shifter.rows" Users)"
RESULT="ВОССТАНОВЛЕНО из $DUMPS: $SUMMARY; сверка с дампом сошлась. Приложение остановлено, запускайте выкат."
exit 0
