#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
case "$#:${1:-}" in
    0:) set -- ;;
    1:--taskbench) set -- tmp/taskbench/plans ;;
    *) echo 'usage: sh Benchmarks/SchedulerChecks/run.sh [--taskbench]' >&2; exit 2 ;;
esac
dir=tmp/scheduler-adversary
mkdir -p "$dir"
export SCHEDULER_CHECK_SDK="$(dotnet --version)"
dotnet build Benchmarks/SchedulerChecks -c Release --artifacts-path "$dir/build" -m:2 --nologo >&2
dotnet "$dir/build/bin/Scheduler/release/Monad.Scheduler.dll" --plan >"$dir/skew.json"
dotnet "$dir/build/bin/SchedulerChecks/release/SchedulerChecks.dll" "$dir/skew.json" "$@"
