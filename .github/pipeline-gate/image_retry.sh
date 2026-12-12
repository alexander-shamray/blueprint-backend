#!/usr/bin/env bash
# The image jobs' retries. An action cannot sit under a shell, so it takes a step
# for each attempt and calls `note` between; `pipeline-gate images` holds that shape.
set -uo pipefail

WAIT_SECONDS="${IMAGE_RETRY_WAIT_SECONDS:-60}"
ATTEMPTS="${IMAGE_RETRY_ATTEMPTS:-2}"

usage() {
  echo "usage: image_retry.sh run <label> <command> [<argument>...] | note <label>" >&2
  echo "IMAGE_RETRY_ATTEMPTS, 1 to 9, is how many attempts run gives the command." >&2
  exit 2
}

# In RUNNER_TEMP because a build's context is the repository root, where a record
# could land in the image the second attempt builds.
note() {
  local record="$RUNNER_TEMP/image-retries.txt" wait
  echo "$1" >> "$record"
  # Longer after each failure of one label, so five attempts ride out ten minutes.
  wait=$((WAIT_SECONDS * $(grep -cxF -- "$1" "$record")))
  echo "::warning::$1 failed; one more attempt in $wait s."
  sleep "$wait"
}

[ "$#" -ge 2 ] || usage
action=$1
label=$2
shift 2

case "$action" in
  note)
    [ "$#" -eq 0 ] || usage
    note "$label"
    ;;
  run)
    [ "$#" -ge 1 ] || usage
    [[ "$ATTEMPTS" =~ ^[1-9]$ ]] || usage
    for ((attempt = 1; attempt < ATTEMPTS; attempt++)); do
      "$@" && exit 0
      note "$label"
    done
    exec "$@"
    ;;
  *)
    usage
    ;;
esac
