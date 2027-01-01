#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Rehearse the saved project with the checkout command and local data only.
set -eu
cd "$(dirname "$0")/../.."
base=Experiments/LibraryDesk
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/desk.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed"
export RestoreSources="$work/feed" NuGetAudit=false
for project in Library LocalRequests
do
    dotnet build "Experiments/$project" -c Release -m:2 -nr:false -v:q \
        --source "$RestoreSources" -p:NuGetAudit=false
done
python3 -IB "$base/check.py"
python3 -IB "$base/session.py"
python3 -IB "$base/Museum/check.py"
python3 -IB "$base/supplier.py"

cp "$base"/Desk.gv* "$work/"
cp "$base/stock.json" "$work/Desk.gv.reads.json"
cd "$work"
give=../../give
entry=Bookshop.Desk.Order
pin=59bd8767fbea940c276a2b9352463402a829fbd553069a79b9920790692ffa3f
grant=c2d014ef300ace20fcea2f3cd769a9237a2565690509dbecb772021230476fe8
"$give" pack Bookshop.Shelf "../../$base/Shelf.gv" > shelf.json
"$give" package --entry "$entry" --module shelf.json "$pin" Desk.gv > order.json
"$give" inspect-effects order.json "$entry" > effects.json
set -- --package --entry "$entry" --module shelf.json "$pin" --table Desk.gv.reads.json
"$give" inspect "$@" Desk.gv > Desk.gv.binding.json
python3 -IB - "$grant" <<'PY'
import hashlib, json, pathlib, sys
load = lambda name: json.loads(pathlib.Path(name).read_bytes())
digest = lambda name: hashlib.sha256(pathlib.Path(name).read_bytes()).hexdigest()
review = load("Desk.gv.binding.json")
assert review["grantSha256"] == sys.argv[1]
assert review["identity"]["read"]["name"] == "host.Bookshop.Shelf.OnHand"
assert review["identity"]["tableSha256"] == digest("Desk.gv.reads.json")
assert review["identity"]["packageSha256"] == digest("order.json")
assert load("effects.json")["packageSha256"].lower() == digest("order.json")
PY
"$give" test "$@" --allow-read "$grant" Desk.gv
printf '3\n' > shelf-number
"$give" run "$@" --allow-read "$grant" Desk.gv shelf-number > file.out
"$give" run "$@" --allow-read "$grant" Desk.gv - < shelf-number > stdin.out
cmp file.out stdin.out
test "$(cat file.out)" = '"7"'

refuses() {
    expected=$1
    shift
    if "$give" "$@" </dev/null > rejected.out 2> rejected.err; then
        echo "Unexpected success: $*" >&2
        exit 1
    fi
    test ! -s rejected.out
    grep -F -e "$expected" rejected.err >/dev/null || { cat rejected.err >&2; exit 1; }
}
refuses '--allow-read' test "$@" Desk.gv
printf '7\n' > shelf-number
refuses 'No local row' run "$@" --allow-read "$grant" Desk.gv shelf-number
# Even with the accepted integer shape and the same stock provider, the
# local table cannot grant a write to a second, ordered receiver.
cat >Submit.gv <<'GV'
namespace Bookshop.Batch;
import Bookshop.Shelf;
ordered inventory int Save(int first, int quantity, int second, int extra);
public int Submit(int first) { return Save(first, Restock(first), first, 0); }
GV
printf '{"schema":"give.project.v3","source":"Submit.gv"}\n' >Submit.gv.json
"$give" package --module shelf.json "$pin" --entry Bookshop.Batch.Submit Submit.gv > submit.json
refuses 'Local cases support pure entries' inspect --package --entry Bookshop.Batch.Submit \
    --module shelf.json "$pin" --table Desk.gv.reads.json Submit.gv
printf '\n' >> Desk.gv.reads.json
refuses '--allow-read' run "$@" --allow-read "$grant" Desk.gv shelf-number
refuses "Missing or incompatible 'host.Bookshop.Shelf.OnHand'" serve order.json
refuses 'Entry packages require a host' explain-plan order.json
refuses 'Entry packages require a host' compile-plan --target cil order.json rejected-cil
refuses 'Entry packages require a host' publish order.json wasm rejected-wasm
test ! -e rejected-cil && test ! -e rejected-wasm || exit 1
echo 'PASS pinned app via checkout command, saved cases, reviewed grant, provider and target refusals'
