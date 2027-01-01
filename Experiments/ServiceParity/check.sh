#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Validate the real generated service, including synchronous failures and
# cancellation. A changed transcript requires review against the original.
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/quote-parity.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed"
dotnet build Experiments/Library -c Release -m:2 -nr:false --source "$work/feed" -v:q
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll \
  build Benchmarks/MatchedNext/Service/Quote.msproj.json "$work/lib"
dotnet build Experiments/ServiceParity -c Release -m:2 -nr:false --source "$work/feed" \
  -p:RuleDir="$work/lib" --artifacts-path "$work/check" -v:q
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" > "$work/results.jsonl"
python3 -B - "$work/results.jsonl" <<'PY'
import hashlib
import pathlib
import sys

observations = pathlib.Path(sys.argv[1]).read_bytes().replace(b"\r\n", b"\n")
if hashlib.sha256(observations).hexdigest() != "f37972b14b9c3bdf861b5b2a4fbc1fe93121c990d304f572d980f2da3d8c44c9":
    raise SystemExit("The Quote observations differ from the verified b100aeb service")
print("PASS 80 Quote observations, trace identity, context, cancellation and overlapping calls")
PY
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" --lifetime
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" --transfer
sh Experiments/ServiceParity/Dual/check.sh "$work/dual" async-independent
