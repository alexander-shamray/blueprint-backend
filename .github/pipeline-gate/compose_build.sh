#!/usr/bin/env bash
# Builds a Compose model's named services, or every one it builds, from the layers compose.yml's `layer-cache` job
# writes from main. Needs no sign-in: the cache is public, and a tag it lacks is a warning and a cold build.
set -euo pipefail

[ "$#" -ge 1 ] || { echo "usage: LAYER_CACHE=<repository> compose_build.sh <model> [<service>...]" >&2; exit 2; }
: "${LAYER_CACHE:?names no layer cache, so every layer would be fetched again}"
model=$1
shift

caches=$(mktemp)
trap 'rm -f "$caches"' EXIT
docker compose -f "$model" config --format json |
  jq --arg cache "$LAYER_CACHE" '{services: (.services | with_entries(select(.value.build) |
    .value = {build: {cache_from: ["type=registry,ref=\($cache):\(.key)"]}}))}' > "$caches"
docker compose -f "$model" -f "$caches" build "$@"
