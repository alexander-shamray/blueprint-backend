#!/usr/bin/env bash
# keep-sql-report.sh <model> <directory>: why the stack's SQL Server failed, kept before the stack is torn down.
# The container's whole log and its log directory, the errorlog and the crash report in it, and the report printed.
# Left out: the memory dump, over a gigabyte, and the binaries the crash handler copies beside it.
set -euo pipefail

model=$1
directory=$2

container=$(docker compose -f "$model" ps -aq sql)
[ -n "$container" ] || { echo "no sql container, so nothing to keep"; exit 0; }

mkdir -p "$directory"
docker logs "$container" > "$directory/container.log" 2>&1
docker cp "$container:/var/opt/mssql/log" - |
  tar -x -C "$directory" --exclude='*.gdmp' --exclude='*.d/bin' --exclude='*.d/lib'

find "$directory/log" -maxdepth 1 -name 'core.sqlservr.*.txt' -exec cat {} +
