#!/usr/bin/env bash
# The images a CI job's suites start, pulled before them so that no pull runs
# inside TestHangLimit, and the check afterwards that none did. docs/testing.md,
# *A hung run ends by itself*, says why.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="${SHARD_IMAGES_ROOT:-$HERE/../..}"
# A pull that stalls is ended and tried again. One that moves takes seconds, and
# near four minutes from a slow registry, so the limit stands clear of that.
PULL_SECONDS="${SHARD_IMAGES_PULL_SECONDS:-300}"
export IMAGE_RETRY_ATTEMPTS="${IMAGE_RETRY_ATTEMPTS:-3}"
export IMAGE_RETRY_WAIT_SECONDS="${IMAGE_RETRY_WAIT_SECONDS:-15}"

usage() {
  echo "usage: shard_images.sh pull <name>... | check" >&2
  echo "A name is rabbitmq, keycloak or a stage of deploy/compose/images/Dockerfile." >&2
  exit 2
}

# The two the stack builds are named by their own Dockerfile's last stage, as
# ComposeImage reads them; the rest by the mirror test_images.py holds to Compose.
image_of() {
  case "$1" in
    rabbitmq) sed -n 's/^FROM \([^ ]*\).*/\1/p' "$ROOT/deploy/compose/rabbitmq/Dockerfile" | tail -n 1 ;;
    keycloak) sed -n 's/^FROM \([^ ]*\).*/\1/p' "$ROOT/deploy/keycloak/phone-sign-in/Dockerfile" | tail -n 1 ;;
    *) sed -n "s/^FROM \([^ ]*\) AS $1\$/\1/p" "$ROOT/deploy/compose/images/Dockerfile" ;;
  esac
}

present() {
  docker image ls --format '{{.Repository}}:{{.Tag}}' | tr -d '\r' | LC_ALL=C sort -u
}

pull() {
  local name image failed=0 images=() pids=()
  for name in "$@"; do
    [[ "$name" =~ ^[a-z0-9-]+$ ]] || usage
    image=$(image_of "$name")
    [ -n "$image" ] || { echo "::error::no Dockerfile names an image for '$name'"; exit 1; }
    images+=("$image")
  done
  for image in "${images[@]}"; do
    bash "$HERE/image_retry.sh" run "Pull of $image" timeout --kill-after=10 "$PULL_SECONDS" docker pull --quiet "$image" &
    pids+=("$!")
  done
  for i in "${!pids[@]}"; do
    wait "${pids[$i]}" || { echo "::error::${images[$i]} was not pulled: its registry is slow or down"; failed=1; }
  done
  [ "$failed" -eq 0 ] || exit 1
  present > "$RUNNER_TEMP/shard-images.txt" || exit 1
}

# What the suites build is named ashamray-test-*, and the reaper's tag is
# Testcontainers' own, so neither is a name `pull` could take.
check() {
  local now late
  now=$(present) || exit 1
  [ -s "$RUNNER_TEMP/shard-images.txt" ] || { echo "::error::no record of what the shard pulled"; exit 1; }
  late=$(LC_ALL=C comm -13 "$RUNNER_TEMP/shard-images.txt" - <<< "$now" \
    | grep -vE '^(ashamray-test-|testcontainers/ryuk:|<none>:)')
  [ -n "$late" ] || exit 0
  echo "::error::a suite pulled inside its hang limit: ${late//$'\n'/, }. Name it in the job's pull step."
  exit 1
}

action="${1:-}"
[ "$#" -eq 0 ] || shift
case "$action" in
  pull) [ "$#" -ge 1 ] || usage; pull "$@" ;;
  check) [ "$#" -eq 0 ] || usage; check ;;
  *) usage ;;
esac
