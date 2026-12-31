#!/usr/bin/env bash
# Builds a Compose model's named services, or every one it builds, from the layers compose.yml's `layer-cache` job
# writes from main. Needs no sign-in: the cache is public, and a tag it lacks is a warning and a cold build.
# A layer the registry does not serve ends the build, so that one failure is tried again.
set -euo pipefail

# How BuildKit words a registry that dropped a transfer, could not be reached, or answered 429 or a server error.
REGISTRY='failed to copy: (httpReadSeeker|read tcp)|failed to do request: '
REGISTRY+='|failed to fetch (anonymous|oauth) token: (Get|Post|Head) "'
REGISTRY+='|unexpected status from [A-Z]+ request to [^ ]+: (429|5[0-9][0-9])'

[ "$#" -ge 1 ] || { echo "usage: LAYER_CACHE=<repository> compose_build.sh <model> [<service>...]" >&2; exit 2; }
: "${LAYER_CACHE:?names no layer cache, so every layer would be fetched again}"
model=$1
shift

caches=$(mktemp)
log=$(mktemp)
trap 'rm -f "$caches" "$log"' EXIT

# Only the line that ends the build names its cause: an earlier one can be a cache it went on without, or a step's own
# output, and a step that failed is quoted there whole.
registry_failed() {
  local cause
  cause=$(grep -E '^(target [^:]+: )?failed to solve: ' "$log" | tail -n 1) || return 1
  [[ $cause != *'failed to solve: process "'* && $cause =~ $REGISTRY ]]
}

docker compose -f "$model" config --format json |
  jq --arg cache "$LAYER_CACHE" '{services: (.services | with_entries(select(.value.build) |
    .value = {build: {cache_from: ["type=registry,ref=\($cache):\(.key)"]}}))}' > "$caches"
for wait in 30 90 0; do
  docker compose -f "$model" -f "$caches" build "$@" 2>&1 | tee "$log" && exit 0
  status=$?
  [ "$wait" -gt 0 ] && registry_failed || exit "$status"
  echo "::warning::The registry did not serve what the build asked for; one more attempt in $wait s."
  sleep "$wait"
done
