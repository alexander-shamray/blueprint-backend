#!/usr/bin/env bash
# Brings a pull request's checkout to `main` as it is now, and names that commit in the step's `sha` output. A run keeps
# its first merge for every rerun, while the images it pulls move on (ADR-331). Needs the whole history, for the merge
# base. HEAD stays where it was: only the index and the files move.
set -euo pipefail

git fetch --quiet origin main
main=$(git rev-parse FETCH_HEAD)
status=0
merged=$(git merge-tree --write-tree --name-only --no-messages HEAD "$main") || status=$?
if [ "$status" -eq 1 ]; then
  echo "::error::This change conflicts with main as it is now, so its model has no published images to be judged on." \
    "Rebase the branch onto main. In conflict: $(tail -n +2 <<< "$merged" | tr '\n' ' ')"
  exit 1
fi
[ "$status" -eq 0 ] || exit "$status"

echo "the model and its files: this change on main at $main"
echo "sha=$main" >> "$GITHUB_OUTPUT"
git read-tree --reset -u "$merged"
