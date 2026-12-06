#!/bin/sh
# The API's contract, written where the clients read it: shared/api holds the
# server's OpenAPI document and the TypeScript types generated from it.
#
#   sh scripts/openapi.sh          rebuild both from the server
#   sh scripts/openapi.sh --check  fail if what is committed is not what the
#                                  server describes (check.sh and CI run this)
#
# The document is read off the compiled server by the Swashbuckle command line,
# without a database and without anything listening: the tool boots the entry
# point against a server of its own that never listens, and starts none of
# the application's background jobs.
set -e

cd "$(dirname "$0")/.."

out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT

dotnet tool restore > /dev/null
dotnet build server/Shifter.csproj --configuration Debug --nologo --verbosity quiet > "$out/build.log" \
  || { cat "$out/build.log"; exit 1; }

# Development, as the document /swagger serves is: the test that holds the two
# to each other reads that one.
(cd server && ASPNETCORE_ENVIRONMENT=Development dotnet swagger tofile \
  --output "$out/swagger.json" bin/Debug/net10.0/Shifter.dll v1 > "$out/swagger.log") \
  || { cat "$out/swagger.log"; exit 1; }

node scripts/openapi-types.mjs "$out/swagger.json" "$out"

if [ "$1" = "--check" ]; then
  if ! diff -u shared/api/openapi.json "$out/openapi.json" || ! diff -u shared/api/schema.ts "$out/schema.ts"; then
    echo "shared/api does not match the server. Run: sh scripts/openapi.sh" >&2
    exit 1
  fi
  echo "shared/api matches the server"
else
  mkdir -p shared/api
  cp "$out/openapi.json" "$out/schema.ts" shared/api/
  echo "shared/api rebuilt"
fi
