#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
bcl="$repo/Experiments/TypesBcl/Binary"
lib="$repo/Experiments/Library/bin/Release/net10.0"
tool="$lib/Monad.Library.dll"
scratch=$(mktemp -d "${TMPDIR:-/tmp}/give-fusion.XXXXXXXX")
trap 'rm -r "$scratch"' EXIT
export TMPDIR="$scratch" TMP="$scratch" TEMP="$scratch"
cd "$scratch"
cp "$here/Bitset.gv" set.gv
cp "$here/Scale.gv" scale.gv
sed 's/public int main/public serial int main/' set.gv > serial.gv
sed 's/public int main/public serial int main/' scale.gv > ordered.gv
sed 's/Ones(second)/Ones(first)/' set.gv > shared.gv
sed 's/a \& b/a ^ b/;s/LE(/BE(/g' set.gv > distance.gv
sed 's/a \& b/a ^ b/;s/LE(left/BE(left/;s/PopCount64/Selected/' set.gv > selected.gv
cat >> selected.gv <<'EOF'

private int Selected(ulong word) {
    var result = 0;
    for (var j = 0; j < 32; j++) {
        result = (int)word[j * 2] + result;
    }
    return result;
}
EOF
sed 's/j < 32/j < 33/;s/j \* 2/(j * 2) \& 63/' selected.gv > duplicate.gv
sed 's/j \* 2/(2147483647 + j) - 2147483647/' selected.gv > index-overflow.gv
sed 's/input\[i\] \* 2/(input[i] * 3 + 37) ^ 9/;s/total = 0/total = 23/' scale.gv > affine.gv
sed 's/total + values\[i\]/total + (100 \/ values[i])/' scale.gv > divide.gv
sed 's/\* 2/\* 1000000/' scale.gv > large.gv
sed 's/values\[i\]/values[i + 1]/' scale.gv > shifted.gv
sed 's/i \* 8/i * 4/g' set.gv > offset.gv
# The package keeps the new calls. The array backend expands them.
sed '/    var first = Intersect/,$d' set.gv > helper.gv
cat >> helper.gv <<'EOF'
    return Overlap(a0, b0) + Overlap(a1, b1);
}

private int Overlap(bytes left, bytes right) {
    return Ones(Intersect(left, right));
}
EOF
for f in set helper serial shared distance selected scale ordered affine divide large shifted offset duplicate index-overflow; do
    dotnet "$tool" package --entry SetOps.main "$f.gv" "$bcl/BitOperations.gv" "$bcl/Endian.gv" \
        "$bcl/TypedEndian.gv" "$bcl/Reinterpret.gv" > "$f.json"
    case "$f" in
        shifted|offset|duplicate|index-overflow)
            if dotnet "$tool" build-arrays "$f.json" "$f" > refusals 2>&1; then exit 1; fi
            grep -q GV3010 refusals && test ! -e "$f" || exit 1 ;;
        *) dotnet "$tool" build-arrays "$f.json" "$f" ;;
    esac
done
if cmp -s set.json helper.json; then exit 1; fi
cmp set/GiveArrays.dll helper/GiveArrays.dll
# Only the catalog changes between these builds. Keep input packages identical.
echo '{"schema":"give.cpu.v1","targets":[]}' > scalar.json
echo '{"schema":"give.cpu.v1","targets":[{"architecture":"any","features":["vector128"],"minimumBytes":32,"wordVectors":2,"maxElementNodes":12}]}' > portable.json
sed 's/"maxElementNodes":12/"maxElementNodes":1/' portable.json > cheap.json
sed 's/32/128/;s/wordVectors":2/wordVectors":8/' portable.json > wide.json
sed 's/"any"/"x64"/;s/"vector128"/"ssse3","vector128"/' wide.json > x64.json
sed 's/"any"/"arm64"/;s/"vector128"/"vector128","advsimd"/' portable.json > arm64.json
cat > base.json <<'EOF'
{"schema":"give.cpu.v1","targets":[
    {"architecture":"x64","features":["vector128"],"minimumBytes":64,"wordVectors":4,"maxElementNodes":12},
    {"architecture":"arm64","features":["vector128"],"minimumBytes":32,"wordVectors":2,"maxElementNodes":12},
    {"architecture":"any","features":["vector128"],"minimumBytes":16,"wordVectors":1,"maxElementNodes":12}
]}
EOF
for variant in scalar portable cheap wide x64 arm64 base; do
    for f in set distance selected scale affine; do
        dotnet "$tool" build-arrays "$f.json" "$variant-$f" --cpu-catalog "$variant.json"
    done
done
for change in 's/32/16/' 's/wordVectors":2/wordVectors":3/' 's/"vector128"/"advsimd"/' \
              's/"any"/"unknown"/' 's/"any"/"any","architecture":"any"/' 's/"any"/"any","extra":true/' \
              's/cpu.v1/cpu.v2/' 's/"vector128"/"vector128","advsimd"/' 's/"vector128"/"vector128","vector128"/' \
              's/"any"/"arm64"/;s/"vector128"/"ssse3","vector128"/' \
              's/"any"/"x64"/;s/"vector128"/"vector128","advsimd"/'; do
    sed "$change" portable.json > bad.json
    if dotnet "$tool" build-arrays set.json rejected --cpu-catalog bad.json > refusals 2>&1; then exit 1; fi
    grep -q MS5299 refusals && test ! -e rejected || exit 1
done
node "$here/wide-popcount.cjs"
for variant in scalar portable; do
    dotnet "$tool" build-arrays wide-selected-lanes.json "$variant-wide-selected-lanes" --cpu-catalog "$variant.json"
done
dotnet fsi --nologo --quiet --lib:"$lib" --exec "$here/check.fsx"
node "$here/wasm.cjs"
dotnet fsi --nologo --quiet --exec "$here/vectors.fsx"
DOTNET_EnableHWIntrinsic=0 dotnet fsi --nologo --quiet --exec "$here/vectors.fsx"
sh "$here/pipelines.sh" "$lib"
sh "$here/transforms.sh" "$lib"
sh "$here/groups.sh" "$lib"
dotnet fsi --nologo --quiet --exec "$here/../Library/KernelFlags.fsx" arrays
