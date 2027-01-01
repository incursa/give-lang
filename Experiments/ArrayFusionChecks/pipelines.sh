#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run inside check.sh's scratch directory with its compiled library.
set -eu
here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
lib=$1
tool="$lib/Monad.Library.dll"
cp "$here/Tickets.gv" tickets.gv
cp "$here/Direct.gv" direct.gv
cp "$here/Signal.gv" signal.gv
cp "$here/Exposure.gv" exposure.gv
cp "$here/Lines.gv" lines.gv
sed 's/sample \& 63/sample \& 127/' exposure.gv > bright.gv
sed 's/sample \& 63/(sample * 10000000) \& 0/' exposure.gv > hidden.gv
sed 's/if (age >= 12) {/if (age < 12) { continue; }/; /^        }$/d' tickets.gv > skip.gv
sed 's/age >= 12/(age \& 1) == 0/' tickets.gv > parity.gv
sed 's/age >= 12/age < 100/' tickets.gv > young.gv
sed 's/age >= 12/age <= 100/' tickets.gv > limit.gv
sed 's/if (age >= 12) {//; /^        }$/d' tickets.gv > full.gv
sed 's/age \* 3 + 25/age * 1000000/' tickets.gv > risk.gv
sed 's/age \* 3 + 25/age * 10000000/' tickets.gv > unsafe.gv
sed 's/Price(ages\[i\])/Price(ages[i + 1])/' tickets.gv > shifted-map.gv
sed 's/age >= 12/120 \/ age > 2/' tickets.gv > fault-test.gv
sed 's/Total(Prices(Paying(ages)))/Total(Prices(Prices(Paying(ages))))/' tickets.gv > chain.gv
for exp in 'return Total(ready);' 'return Total(ready) + Count(ready);' 'return Total(ready) + Total(kept);'; do
    case "$exp" in
        *Count*) f=length; modifier= ;;
        *kept*) f=twice; modifier= ;;
        *) f=barrier; modifier=serial ;;
    esac
    sed "s/public int main/public $modifier int main/;s/return Total(Prices(Paying(ages)));/var kept = Paying(ages); var ready = Prices(kept); $exp/" tickets.gv > "$f.gv"
done
for f in exposure bright hidden lines tickets direct skip parity young limit full signal chain risk length twice barrier unsafe shifted-map fault-test; do
    entry=Admissions.main
    case "$f" in
        signal) entry=Radio.main ;;
        exposure|bright|hidden) entry=Camera.main ;;
        lines) entry=LogFile.main ;;
    esac
    dotnet "$tool" package --entry "$entry" "$f.gv" > "$f.json"
    case "$f" in
        unsafe|shifted-map|fault-test|hidden)
            if dotnet "$tool" build-arrays "$f.json" "$f" > error.txt 2>&1; then exit 1; fi
            grep -q GV3010 error.txt && test ! -e "$f" || exit 1 ;;
        *) dotnet "$tool" build-arrays "$f.json" "$f" ;;
    esac
done
# Equivalent helper boundaries change the package, but preserve emitted code.
sed 's/Square(levels\[i\])/levels[i] * levels[i]/; /private int Square/,/^}/d' exposure.gv > inline.gv
dotnet "$tool" package --entry Camera.main inline.gv > inline.json
dotnet "$tool" build-arrays inline.json inline
if cmp -s exposure.json inline.json; then exit 1; fi
cmp exposure/GiveArrays.dll inline/GiveArrays.dll
dotnet fsi --nologo --quiet --lib:"$lib" --exec "$here/pipelines.fsx"
DOTNET_EnableHWIntrinsic=0 dotnet fsi --nologo --quiet --lib:"$lib" --exec "$here/pipelines.fsx"
