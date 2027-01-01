#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run inside the fusion suite's temporary directory.
set -eu
here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
tool="$1/Monad.Library.dll"
mkdir grouped
cd grouped
cp "$here/Orders.gv" "$here/Telemetry.gv" .
sed 's/var order = ReadOrder(data, j \* 4);/var start = j * 4; var store = (data[start] \& 3) * 256 + data[start + 1]; var order = Order(store, data[start + 2] \& 31, data[start + 3]);/' Orders.gv > Inline.gv
sed 's/\& 31/\& 63/' Orders.gv > Overflow.gv
sed 's/\& 3)/\& 7)/' Orders.gv > KeyRange.gv
sed 's/groups\[key\]/groups[0]/' Orders.gv > ReadKey.gv
sed 's/prior.revenue + cost/prior.items + cost/' Orders.gv > Cross.gv
sed 's/start + 3/start + 4/' Orders.gv > Overread.gv
sed 's/Byte(x \& 255)/Byte(x)/' Orders.gv > Narrow.gv
sed 's/Totals(0, 0, 0, 0)/Totals(1, 0, 0, 0)/' Orders.gv > Seed.gv
sed 's/ requires(ByteCount(data) % 4 == 0)//' Orders.gv > Partial.gv
sed 's/public bytes main/public serial bytes main/' Orders.gv > Ordered.gv
sed 's/j < ByteCount(data) \/ 4/j < ByteCount(data) \/ 3/' Orders.gv > WrongStride.gv

# Exercise a mixed vector and a scalar tail in the same group, with
# the same observable result as the two-field implementation.
sed -e 's/int highest;/int highest; int floor; int samples; int tail;/' \
    -e 's/Reading(0, 0)/Reading(0, 0, 0, 0, 0)/' \
    -e 's/return Reading(sample.value + old.total, high);/var low = if (sample.value < old.floor) { sample.value } else { old.floor }; var tail = if (sample.value > old.tail) { sample.value } else { old.tail }; return Reading(sample.value + old.total, high, low, old.samples + 1, tail);/' \
    -e 's/Byte(row.highest)/Byte((row.tail + row.floor) \& 255)/' Telemetry.gv > MixedRows.gv

for name in Orders Inline Telemetry MixedRows Overflow KeyRange ReadKey Cross Overread Narrow Seed Partial Ordered WrongStride; do
    entry=Warehouse.main
    case "$name" in Telemetry|MixedRows) entry=Monitoring.main ;; esac
    dotnet "$tool" package --entry "$entry" "$name.gv" > "$name.json"
    case "$name" in
        Orders|Inline|Telemetry|MixedRows) dotnet "$tool" build-arrays "$name.json" "$name" ;;
        *)
            if dotnet "$tool" build-arrays "$name.json" "$name" > error.txt 2>&1 ||
                ! grep -q GV3010 error.txt || test -e "$name"; then
                echo "Incorrect grouped rejection for $name" >&2
                cat error.txt >&2
                exit 1
            fi ;;
    esac
done
if cmp -s Orders.json Inline.json; then exit 1; fi
cmp Orders/GiveArrays.dll Inline/GiveArrays.dll
grep -q '"packedLittleEndian":true' Orders/api.json
grep -q '"vectorBlocks":1' Orders/api.json
grep -q '"packedLittleEndian":false' Telemetry/api.json
dotnet fsi --nologo --quiet --lib:"$1" --exec "$here/groups.fsx"
DOTNET_EnableHWIntrinsic=0 dotnet fsi --nologo --quiet --lib:"$1" --exec "$here/groups.fsx"
