#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# From any working directory. All hooks run in the fake in-process host.
set -eu
cd "$(dirname "$0")/../.."
checks=Experiments/OrderedHelperChecks
dotnet build "$checks" -c Release -m:2 -nr:false -v:q
dotnet build Experiments/Library -c Release -m:2 -nr:false -v:q
runner=$checks/bin/Release/net10.0/OrderedHelperChecks.dll
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
dotnet "$runner"

mkdir -p tmp
dir=$(mktemp -d tmp/ordered-helper.XXXXXXXX)
trap 'rm -rf "$dir"' EXIT
desk=Experiments/LibraryDesk
pin=59bd8767fbea940c276a2b9352463402a829fbd553069a79b9920790692ffa3f
dotnet "$cli" pack Bookshop.Shelf "$desk/Shelf.gv" >"$dir/shelf.json"
dotnet "$cli" package --entry Bookshop.Batch.Place "$desk/Shelf.gv" "$desk/Batch.gv" >"$dir/batch.json"
dotnet "$cli" package --module "$dir/shelf.json" "$pin" --entry Bookshop.Batch.Place "$desk/Batch.gv" >"$dir/sealed.json"
cmp "$dir/batch.json" "$dir/sealed.json"
dotnet "$runner" --batch "$dir/batch.json" "$desk/Batch.gv" "$dir/shelf.json" "$pin"

cat >"$dir/Lib.gv" <<'GIVE'
namespace Lib;
ordered http bytes Call(string endpoint);
public bytes Get(string endpoint){return Call(endpoint);}
GIVE
cat >"$dir/Client.gv" <<'GIVE'
namespace Client; import Lib;
public bytes Read(){return Get("source");}
GIVE
for name in Lib Client; do
    printf '{"schema":"give.project.v3","source":"%s.gv"}\n' "$name" >"$dir/$name.gv.json"
done
dotnet "$cli" package --entry Client.Read "$dir/Lib.gv" "$dir/Client.gv" >"$dir/read.json"
dotnet "$runner" "$dir/read.json"
if [ -n "${PRIOR_ORDERED_READER:-}" ]; then
    dotnet "$PRIOR_ORDERED_READER" "$dir/read.json"
fi
