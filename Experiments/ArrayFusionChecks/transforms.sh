#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run in the fusion suite scratch directory.
set -eu
here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
tool="$1/Monad.Library.dll"
cp "$here/Contrast.gv" Contrast.gv
# Odd pitch gives nonempty neighborhoods on the checked runner's tiny cases
# and forces a mix of full 16-byte blocks and tails across worker boundaries.
sed 's/Width = 1024/Width = 19/' "$here/Edges.gv" > Edges.gv
cp "$here/Pulse.gv" Pulse.gv
cp "$here/Curve.gv" Curve.gv
cp "$here/Smooth.gv" Smooth.gv
# The unguarded consumer must see a real zero at each skipped position.
# Use both positive-only and negative-only taps, then a repeated same-index read.
sed '/^public bytes main/,$d' Curve.gv > Mixed.gv
cat >> Mixed.gv <<'EOF'

private int Shift(bytes src, int i) {
    if (i >= ByteCount(src) - 17) { return 0; }
    return src[i + 17];
}
private bytes Forward(bytes src) {
    var result = Utf8("");
    for (var i = 0; i < ByteCount(src); i++) {
        result = ConcatBytes(result, Byte(Shift(src,i)));
    }
    return result;
}
private int Lag(bytes src, int i) {
    if (i < 9) { return 0; }
    return src[i - 9];
}
private bytes Back(bytes src) {
    var result = Utf8("");
    for (var i = 0; i < ByteCount(src); i++) {
        result = ConcatBytes(result, Byte(Lag(src,i)));
    }
    return result;
}
private bytes Twice(bytes src) {
    var result = Utf8("");
    for (var i = 0; i < ByteCount(src); i++) {
        result = ConcatBytes(result, Byte((src[i] + src[i]) / 2));
    }
    return result;
}
public bytes main(bytes samples) {
    return Twice(Invert(Forward(Back(Reduce(samples)))));
}
EOF
sed 's/17/9000/g' Mixed.gv > Far.gv
cp "$here/Rare.gv" Rare.gv
# Large pointwise expressions must keep normal JIT tiering. An even
# number of XORs with the same constant leaves the reference output unchanged.
awk '/Byte[(]adjusted[)]/ {
    expr="adjusted"
    for (i=0;i<4;i++) {
        for (j=0;j<26;j++) expr=expr " ^ 65537"
        print "        var wide" i " = " expr ";"
        expr="wide" i
    }
    sub(/Byte[(]adjusted[)]/,"Byte(" expr ")")
} { print }' Rare.gv > LongTable.gv
cp "$here/Channels.gv" Channels.gv
sed '/^private int Channel(/d; /^private int Ticks(/d; s/Channel(code)/code \& 15/; s/Ticks(code)/(1 + code \/ 16)/; s/Channel(events\[i\])/events[i] \& 15/' Channels.gv > EventsInline.gv
sed 's/elapsed \& 255/if (events[i] == 2) { 300 } else { elapsed \/ events[i] }/' Channels.gv > Faults.gv
sed 's/bins\[level\] + 1/bins[level] + 2/' Contrast.gv > DoubleWeight.gv
sed 's/bins\[level\] + 1/bins[level] + 2047/' Contrast.gv > scan-bound.gv
# Exercise a constant destination, the largest safe weight, a zero weight
# whose output still matters, reversed operands and equivalent key expressions.
sed 's/return eventCode \& 15/return 7/;s/1 + eventCode \/ 16/2047/' Channels.gv > MaxWeight.gv
sed 's/1 + eventCode \/ 16/0/;s/elapsed \& 255/elapsed + 19/' Channels.gv > ZeroWeight.gv
sed 's/bins\[channel\] + Ticks(code)/Ticks(code) + bins[15 \& code]/' Channels.gv > Reversed.gv
sed 's/1 + eventCode \/ 16/2048/' Channels.gv > excessive.gv
sed 's/1 + eventCode \/ 16/eventCode - 1/' Channels.gv > negative.gv
sed 's/1 + eventCode \/ 16/1 \/ eventCode/' Channels.gv > divisor.gv
sed 's/1 + eventCode \/ 16/(eventCode * 10000000) \& 1/' Channels.gv > intermediate.gv
sed 's/return eventCode \& 15/return eventCode + 1/' Channels.gv > range.gv
sed 's/summary\[Channel(events\[i\])\]/summary[events[i] + 1]/' Channels.gv > read-range.gv
sed 's/bins\[channel\] + Ticks(code)/bins[code] + Ticks(code)/' Channels.gv > different.gv
sed 's/Ticks(code)/j/' Channels.gv > depends.gv
sed 's/Ticks(code)/bins[1]/' Channels.gv > other-bin.gv
sed 's/if (bins\[value\] < 3) { 0 } else { value }/if (value == 2) { 300 } else { bins[value] \/ value }/' Rare.gv > Bad.gv
sed 's/level, bins\[level\] + 1/level, bins[0] + 1/' Rare.gv > wrong-key.gv
sed 's/Byte(adjusted)/Byte(adjusted + i)/' Rare.gv > position.gv
sed 's/bins = Append(bins, 0)/bins = Append(bins, 1)/' Rare.gv > seed.gv
sed 's/total = total + bins\[i\]/total = total + bins[i] * 10000000/' Contrast.gv > unsafe-scan.gv
sed 's/var level = pixels\[j\]/var level = pixels[j + 1]/' Contrast.gv > shifted-read.gv
sed 's/public bytes main/public serial bytes main/' Contrast.gv > ordered-map.gv
indexed="Channels EventsInline Faults DoubleWeight scan-bound Reversed ZeroWeight MaxWeight excessive negative divisor intermediate range read-range different depends other-bin"
for name in $indexed Contrast Rare LongTable Bad Edges Pulse Curve Mixed Far Smooth wrong-key position seed unsafe-scan shifted-read ordered-map; do
    case "$name" in
        Contrast|DoubleWeight|scan-bound|unsafe-scan|shifted-read|ordered-map) entry=Photo.main ;;
        Edges) entry=Camera.main ;;
        Pulse) entry=Signal.main ;;
        Curve|Mixed|Far) entry=Levels.main ;;
        Smooth) entry=Sensors.main ;;
        Rare|LongTable|Bad|wrong-key|position|seed) entry=Suppress.main ;;
        *) entry=Events.main ;;
    esac
    dotnet "$tool" package --entry "$entry" "$name.gv" > "$name.json"
    case "$name" in
        Channels|EventsInline|Faults|DoubleWeight|Reversed|ZeroWeight|MaxWeight|Contrast|Rare|LongTable|Bad|Edges|Pulse|Curve|Mixed|Far|Smooth) dotnet "$tool" build-arrays "$name.json" "$name" ;;
        *)
            if dotnet "$tool" build-arrays "$name.json" "$name" >error.txt 2>&1; then
                echo "Unexpected transform accepted for $name" >&2
                exit 1
            fi
            grep -q GV3010 error.txt && test ! -e "$name" || exit 1 ;;
    esac
done
# The proof compares read and write keys by value on the byte domain.
# Neither helper calls nor operand order should survive in the hot path.
for other in EventsInline Reversed; do
    cmp Channels/GiveArrays.dll "$other/GiveArrays.dll"
    if cmp -s Channels.json "$other.json"; then exit 1; fi
done
grep -q '"strategy":"count-then-regroup"' Channels/api.json
dotnet fsi --nologo --quiet --lib:"$1" --exec "$here/transforms.fsx"
DOTNET_EnableHWIntrinsic=0 dotnet fsi --nologo --quiet --lib:"$1" --exec "$here/transforms.fsx" --portable
