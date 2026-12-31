#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
dotnet build Benchmarks/Scheduler -c Release -m:2 --nologo
app=Benchmarks/Scheduler/bin/Release/net10.0/Monad.Scheduler.dll
dotnet "$app" --check > tmp/scheduler-checks.json
cat tmp/scheduler-checks.json
dotnet "$app" --plan > tmp/scheduler-plan.json
dotnet "$app" --trace > tmp/scheduler-trace.json
dotnet "$app" --bench > tmp/scheduler-samples.json
echo "Wrote tmp/scheduler-{checks,plan,trace,samples}.json"
