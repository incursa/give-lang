#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
pilot=Experiments/DomainPilot
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/domain-pilot.XXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP TERM
mkdir "$work/feed" "$work/Consumer"
build() {
    dotnet build "$1" -c Release --source "$work/feed" --artifacts-path "$work/artifacts" \
        --nologo -v:q -o "$2" >&2
}
build Experiments/Library "$work/tool"
dotnet "$work/tool/Monad.Library.dll" build "$pilot/Rules/Renewal.msproj.json" "$work/lib" >&2
build Experiments/Adapters/Generator "$work/generator"
generator="$work/generator/Generator.dll"
facade="$work/Consumer/Assessment.g.cs"
for action in generate verify; do
    dotnet "$generator" "$action" "$work/lib/api.json" "$pilot/Rules/adapter.json" "$facade" >&2
done
cp "$pilot"/Consumer/*.cs "$pilot"/Consumer/*.csproj "$work/Consumer/"
build "$work/Consumer" "$work/app"
dotnet "$work/app/Consumer.dll" "$@"

if [ "${1-}" = "--test" ]; then
    # Prove the consuming compiler rejects a real argument-order mistake.
    echo 'using Renewals; using Renewals.Generated;
    class Swapped {
        RenewalRequest Make() => new(new AccountId(42), new MembershipId(801), default, null);
    }' > "$work/Consumer/Swapped.cs"
    if build "$work/Consumer" "$work/negative" > "$work/swap.log" 2>&1; then
        echo 'Swapped ID types unexpectedly compiled.' >&2
        exit 1
    fi
    grep -q 'CS1503.*AccountId.*MembershipId' "$work/swap.log" || { cat "$work/swap.log" >&2; exit 1; }
    echo 'PASS C# rejected swapped account and membership IDs (CS1503)'
fi
