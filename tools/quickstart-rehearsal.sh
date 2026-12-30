#!/bin/sh
# Run the README's quickstart from an empty machine and refuse to finish unless it worked.
#
# <b>Because the README's promise had stopped being true and nothing was reading it —
# [D-19](../docs/architecture-debt.md).</b> That row says the quickstart needs the repository
# and a working Docker build rather than a `docker pull`, which is about *publishing*. What
# nobody was checking is the smaller and worse thing: whether the four commands work at all.
# Measured 2026-09-02 on a clean volume, they did not. `docker compose up` reported the
# datastore **healthy** and left the server `Exited (1)` with *Failed to connect to
# 172.22.0.2:5432 -- Connection refused*, because the datastore's health check ran
# `pg_isready` with no host: that connects over the unix socket, and the postgres image runs a
# temporary server on that socket while it initialises a fresh volume, deliberately not on TCP.
# The check went green during initialisation and the server started into nothing.
#
# <b>The check's own comment named the failure it did not test for</b> -- *starting it before
# PostgreSQL accepts connections turns a race into a crash loop that looks like a bug in the
# server* -- which is why this script exists rather than a second comment.
#
# <b>It runs the README's commands, not equivalents of them.</b> A rehearsal that sets up the
# database its own way proves that a database can be set up; the thing worth proving is that
# what a reader is told to type does what they were told it would.
#
# <b>It destroys its own volumes at both ends.</b> The failure only appears on a *fresh* store,
# so a rehearsal that reused one would pass for ever after the first run.
#
# Usage:  tools/quickstart-rehearsal.sh [port]
set -eu

PORT=${1:-8543}

# The repository, wherever this is run from. Read by the D-258 step for README.md, and
# written because the first version of that step used $ROOT without defining it -- under
# `set -u` the rehearsal would have aborted there, and the release gate would have gone red
# on a quickstart that works.
ROOT=$(cd "$(dirname "$0")/.." && pwd)
PROJECT=graticula-quickstart-rehearsal
COMPOSE="docker compose -p $PROJECT"

export GIS_PORT="$PORT"

clean() {
  printf '\n-- removing the rehearsal stack and its volumes\n'
  $COMPOSE down -v >/dev/null 2>&1 || true
}
trap clean EXIT

# <b>A step's output shortened, and its failure kept</b> -- [D-393](../docs/architecture-debt.md).
# The three steps below used to be `cmd 2>&1 | tail -n`, and a pipeline's status is its last
# command's: `tail` succeeded, so a failed build was not a failed step. On 2026-11-08 the image
# build died on a network timeout, the next step migrated the store with the last *released*
# image, and the rehearsal failed later as a schema mismatch it was not. `set -o pipefail`
# would say it in bash; this is `sh`, so the output goes to a file and the status is the
# command's own. On failure the last forty lines are shown, not the last one.
#   step <lines to show> <command...>
step() {
  lines=$1
  shift
  log=$(mktemp)
  if "$@" >"$log" 2>&1; then
    tail -n "$lines" "$log"
    rm -f "$log"
  else
    status=$?
    tail -n 40 "$log"
    rm -f "$log"
    printf 'FAIL: `%s` exited %s, and the rehearsal stops here rather than run the next step on another build.
' "$*" "$status"
    exit 1
  fi
}

clean

# <b>Build both images before anything runs them, and `--build` on step 3 was not enough.</b>
# `compose.yaml` gives each service an `image:` as well as a `build:`, so a `run` or an `up`
# with no `--build` uses the last *released* image when one has been published. Step 3 said so
# and forced the source path; steps 1 and 2 did not, and step 2 is the one that writes to the
# database. So the rehearsal migrated the store with the released binary and then started the
# tree's server against it.
#
# <b>Which is invisible until the schema moves.</b> Measured 2026-09-05, on the commit that
# added migration 38: the released image migrated the store to 37, the built server refused to
# start against it -- *server is built for schema 38, and the platform store is at 37* -- and
# the rehearsal reported that the README's four commands do not work. They do. What did not
# work was testing two different builds and calling them one deployment.
step 1 $COMPOSE build

printf '== 1. keygen ==\n'

# The README pipes this into .env by hand; here it goes straight into the variable the
# compose file reads, because a rehearsal that edits a file in the working tree is a
# rehearsal that leaves something behind.
GIS_SECRET_KEY=$($COMPOSE run --rm --no-deps server keygen 2>/dev/null | tail -1 | tr -d ' \r')
export GIS_SECRET_KEY

case "$GIS_SECRET_KEY" in
  ????????????????????????????????????????????) : ;;
  *)
    printf 'keygen did not print a 44-character base64 key; it printed %s characters.\n' \
      "${#GIS_SECRET_KEY}"
    exit 1
    ;;
esac

printf '   a key was printed\n'

printf '== 2. migrate --apply ==\n'
step 2 $COMPOSE run --rm server migrate --apply

printf '== 3. up ==\n'

# `--build` is redundant now that everything is built above, and it stays because it is what
# that comment is about: without it, this pulls the last published image and tests that
# instead of the tree it was run from, which is the one thing a rehearsal in CI must not do.
step 2 $COMPOSE up -d --build

# <b>The server, not the datastore.</b> The whole point is that the datastore reporting itself
# healthy proved nothing about whether the server could reach it.
i=0
while [ "$i" -lt 30 ]; do
  code=$(curl -sk -o /dev/null -w '%{http_code}' "https://127.0.0.1:$PORT/healthz/live" || true)

  if [ "$code" = "200" ]; then
    printf '   the server answers /healthz/live after %s seconds\n' "$((i * 2))"
    break
  fi

  i=$((i + 1))
  sleep 2
done

if [ "$code" != "200" ]; then
  printf '\nThe server never answered /healthz/live. What the stack looks like:\n'
  $COMPOSE ps -a
  printf '\nThe server said:\n'
  $COMPOSE logs --no-log-prefix server 2>&1 | tail -30
  exit 1
fi

state=$($COMPOSE ps -a --format '{{.Name}} {{.Status}}' | grep server || true)

case "$state" in
  *Exited*)
    printf '\nThe server container has exited: %s\n' "$state"
    $COMPOSE logs --no-log-prefix server 2>&1 | tail -30
    exit 1
    ;;
esac

printf '== 4. setup ==\n'

TOKEN=$($COMPOSE logs --no-log-prefix server 2>&1 \
  | grep -A2 'One-time setup token' | tail -1 | tr -d ' \r')

if [ -z "$TOKEN" ]; then
  printf 'The server printed no setup token, so a first-time reader has no way in.\n'
  $COMPOSE logs --no-log-prefix server 2>&1 | tail -30
  exit 1
fi

printf '   a setup token was printed\n'

# <b>The mistake before the success -- D-257.</b> A reader copying a token out of a log is the
# first step of this quickstart whose input is not literal, and it is the step nothing tested:
# `grep -rn 'rest/setup' tests/` found nothing at all on 2026-09-10. The refusal used to say the
# token had been used or had expired and to restart the server, which is wrong advice for a
# typo and sends the reader away from their own error.
#
# <b>Asserted on the sentence, not only on the status.</b> A 403 is right either way; what was
# wrong was what it said. And the good token is used immediately afterwards, which proves the
# bad attempt spent nothing -- the thing that made the old sentence provably false.
refusal=$(curl -sk \
  -X POST "https://127.0.0.1:$PORT/rest/setup" \
  -H 'Content-Type: application/json' \
  -d "{\"token\":\"not-a-token\",\"name\":\"root\",\"password\":\"a properly long quickstart password\"}")

case "$refusal" in
  *"not one this server is holding"*) : ;;
  *)
    printf 'A token this server never issued was refused with:\n  %s\n' "$refusal"
    printf 'It should say it is not one this server is holding, and that the token is worth\n'
    printf 'checking before restarting -- D-257.\n'
    exit 1
    ;;
esac

printf '   an unknown token is refused in its own words\n'

answer=$(curl -sk -o /dev/null -w '%{http_code}' \
  -X POST "https://127.0.0.1:$PORT/rest/setup" \
  -H 'Content-Type: application/json' \
  -d "{\"token\":\"$TOKEN\",\"name\":\"root\",\"password\":\"a properly long quickstart password\"}")

if [ "$answer" != "200" ]; then
  printf 'Setup answered %s rather than 200.\n' "$answer"
  exit 1
fi

printf '   the administrator was created\n'

# <b>And the surfaces answer, which is the thing a reader came for.</b> Before setup every one
# of these is a 503 by design; a rehearsal that stopped at the token would not notice a server
# that stayed refusing.
for path in "/rest/info?f=json" "/rest/services?f=json"; do
  code=$(curl -sk -o /dev/null -w '%{http_code}' "https://127.0.0.1:$PORT$path")

  if [ "$code" != "200" ]; then
    printf '%s answered %s after setup, not 200.\n' "$path" "$code"
    exit 1
  fi

  printf '   %s answers 200\n' "$path"
done

# <b>Something to look at -- D-258.</b> The four commands leave a server with nothing in it,
# and until 2026-09-10 the README's next section asked for a PostGIS of the reader's own.
# That was repaired by a section that imports a three-feature GeoJSON, walked once before it
# was written -- and then nothing walked it again. This gate ran every step above it and
# stopped short of the one step whose whole purpose is to put something in front of the
# reader, so the section could rot on the first commit that changed the import.
#
# <b>The GeoJSON is read out of README.md rather than copied here</b>, for this file's own
# reason: a rehearsal that brings its own data proves that some data can be imported, and
# what is worth proving is that the data the reader is told to paste goes in. An edit that
# made the README's collection invalid fails this step; a copy here would go on passing.
# <b>Under the README's own file name</b>, in a directory of its own. The import looks
# inside archives by extension, and a plain upload is sent as `places.geojson` in the
# README; a temp name without the extension would be the one difference between this step
# and the command it claims to be running.
SCRATCH="$(mktemp -d)"
PLACES="$SCRATCH/places.geojson"

sed -n "/^cat > places.geojson <<'EOF'\$/,/^EOF\$/p" "$ROOT/README.md" \
  | sed '1d;$d' > "$PLACES"

if [ ! -s "$PLACES" ]; then
  printf 'README.md has no places.geojson heredoc, so the section this step walks is gone.\n'
  exit 1
fi

# <b>Public, because the section's sentence is that any client can open it -- and this step
# found that it could not.</b> Its first run (v1.0.9, 2026-09-11) imported the README's
# GeoJSON and then asked for the layer without a token, which is what a client does, and got
# *No layer 'places' is visible to you*: an import is private to its maker unless it says
# otherwise, and the README's command did not say. The section had been walked once, with a
# token, so the walk never met it. Two releases were refused at this gate before the README
# was corrected -- which is the gate doing its job rather than getting in the way.
#
# <b>Checked in the README rather than only sent from here</b>, so that deleting the flag from
# the README fails this step instead of leaving a rehearsal that passes on its own flag while
# the reader's layer goes private again.
if ! grep -q 'file=@places.geojson" -F "sharing=public"' "$ROOT/README.md"; then
  printf 'The README'"'"'s import no longer shares the layer, so its sentence that any client\n'
  printf 'can open it is false -- an import is private to its maker by default. D-258.\n'
  exit 1
fi

# The password is the one this script set, which is the reader's own choice in the README.
# The token is read without jq: the README uses it, and a runner that lacks it would fail
# here for a reason that has nothing to do with the product.
SIGNED=$(curl -sk -X POST "https://127.0.0.1:$PORT/rest/auth/login" \
  -H 'Content-Type: application/json' \
  -d '{"name":"root","password":"a properly long quickstart password"}' \
  | sed -n 's/.*"token":"\([^"]*\)".*/\1/p' || true)

if [ -z "$SIGNED" ]; then
  printf 'Signing in as the administrator setup just created returned no token.\n'
  exit 1
fi

imported=$(curl -sk -o /dev/null -w '%{http_code}' \
  -X POST "https://127.0.0.1:$PORT/admin/hosted/import" \
  -H "Authorization: Bearer $SIGNED" \
  -F "name=places" -F "file=@$PLACES" -F "sharing=public" || true)

rm -rf "$SCRATCH"

case "$imported" in
  2??) : ;;
  *)
    printf 'The README'"'"'s import answered %s, so a reader with no database of their own\n' "$imported"
    printf 'still ends the quickstart with nothing to look at -- D-258.\n'
    exit 1
    ;;
esac

printf '   the README'"'"'s GeoJSON was imported\n'

# <b>And a client can open it</b>, which is the sentence the section ends on. Counted rather
# than fetched, so the assertion is about the three features the reader pasted and not about
# whatever shape the document happens to take.
counted=$(curl -sk \
  "https://127.0.0.1:$PORT/rest/services/hosted/places/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json" || true)

case "$counted" in
  *'"count":3'*) : ;;
  *)
    printf 'hosted/places/FeatureServer/0 answered %s, not a count of 3.\n' "$counted"
    exit 1
    ;;
esac

printf '   hosted/places/FeatureServer/0 serves the three features\n'

# <b>And a tile is built once, not on every request.</b> From the first image until v1.0.49 the
# tile cache lived under /app, which the server's user cannot write: it logged one warning, bypassed
# itself, and every tile was rebuilt -- while every check above stayed green, because a bypassed
# cache still serves the tile. The second request has to say HIT. z0/0/0 holds the README's three
# points; a point survives any zoom.
tile="https://127.0.0.1:$PORT/rest/services/hosted/places/VectorTileServer/tile/0/0/0.pbf"
curl -sk -o /dev/null "$tile" || true
cached=$(curl -sk -o /dev/null -D - "$tile" | tr -d '\r' | sed -n 's/^[Xx]-[Tt]ile-[Cc]ache: *//p' || true)

if [ "$cached" != "HIT" ]; then
  printf 'The same tile asked twice answered x-tile-cache: %s the second time, not HIT.\n' "${cached:-<none>}"
  printf 'The tile cache is not storing. What the server said about it:\n'
  $COMPOSE logs --no-log-prefix server 2>&1 | grep -i 'tile cache' | tail -5
  exit 1
fi

printf '   a tile asked twice comes from the tile cache the second time\n'

# <b>And a query can arrive compressed -- ADR-068.</b> Asked for brotli, a FeatureServer query
# answers brotli; a regression in the middleware's placement would otherwise pass every step here.
encoding=$(curl -sk -o /dev/null -D - -H 'Accept-Encoding: br' \
  "https://127.0.0.1:$PORT/rest/services/hosted/places/FeatureServer/0/query?where=1%3D1&outFields=*&f=json" \
  | tr -d '\r' | sed -n 's/^[Cc]ontent-[Ee]ncoding: *//p' || true)

if [ "$encoding" != "br" ]; then
  printf 'A query asked for brotli answered Content-Encoding: %s.\n' "${encoding:-<none>}"
  exit 1
fi

printf '   a query asked for brotli answers brotli\n'

# <b>And the image can run both of its siblings -- D-235, found on 2026-09-16.</b> The server says
# so itself at startup, once, and every published image had been saying the opposite: *the geometry
# overlay worker is not installed* and *the import reader is not installed*, so no shipped server
# could answer a GeometryServer overlay or import a File Geodatabase or a shapefile. Every check
# above passed throughout, because none of them asks for either. The Dockerfile asserts the files
# are in the image; this asserts the running server found them, which is the claim that matters.
missing=$($COMPOSE logs --no-log-prefix server 2>&1 | grep -c 'is not installed at' || true)

if [ "${missing:-0}" != "0" ]; then
  printf 'The server reported a sibling it cannot run:\n'
  $COMPOSE logs --no-log-prefix server 2>&1 | grep -A1 'is not installed at' | head -8
  exit 1
fi

printf '   the overlay worker and the import reader are both runnable from the image\n'

# <b>And DuckDB opens a folder in the running image -- ADR-066 condition 5.</b> The Dockerfile fails if
# the library is missing; that a container actually opens a GeoParquet folder had been observed only on
# the showcase, which is arm64. This runner is amd64, so the two architectures are both seen. An empty
# folder is enough: the probe answers with the engine that read it, and there is no engine without the
# library loading. The image's own root is that folder: the container's file system is read-only, so
# the first version of this step, which made a folder beneath it, could not.
probed=$(curl -sk -X POST "https://127.0.0.1:$PORT/admin/datasources/test" \
  -H "Authorization: Bearer $SIGNED" -H 'Content-Type: application/json' \
  -d '{"kind":"geoparquet","path":"/data/geoparquet"}' || true)

case "$probed" in
  *"DuckDB v"*"found no .parquet files"*) ;;
  *)
    printf 'Probing a GeoParquet folder in the image did not name DuckDB. It answered:\n  %s\n' "$probed"
    exit 1
    ;;
esac

printf '   DuckDB opens a GeoParquet folder in the image (%s)\n' "$(uname -m)"

# <b>And the image's Python runs one task of each module of the hosted tasks -- ADR-376 condition 3.</b>
# A module imports what it needs inside its tasks, so a package the image lacks shows only when a task
# runs. The tests come from the repository; everything they import comes from the image, and the run
# has no network, as a task's own run has none.
tasks=$(docker run --rm --network none --tmpfs /tmp:exec,size=1g -v "$ROOT/src/grapy/tests:/app/grapy/tests:ro" \
  -w /app/grapy/tests --entrypoint /opt/grapy/bin/python "$($COMPOSE images -q server | head -1)" \
  -B -W ignore -m unittest test_hosted_modules 2>&1) || {
  printf 'A module of the hosted tasks does not run in the image:\n%s\n' "$tasks"
  exit 1
}

printf '   every module of the hosted tasks runs in the image: %s\n' "$(printf '%s' "$tasks" | grep '^Ran')"

printf '\nThe quickstart works, in the order the README gives it.\n'
