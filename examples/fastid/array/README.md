# FastId with a variable-size series

[Alphabet.gv](Alphabet.gv) imports the [Series library](../../../Experiments/ArrayExamples/Series.gv). The library supplies an immutable collection that can grow. The client owns the alphabet, validation, aliases and missing value. Its only export is `Incursa.FastDigits.Digit(char)`. Use it with the existing [parser](../seventh/Parse.gv), which uppercases the input, and [encoder](../library/Codec.gv).

The initializer starts an empty `Series<int>` and pushes 43 copies of `-1`, one address for each code from `0` through `Z`. It then visits the 32 symbols in encoder order. Each must be a digit or an uppercase letter other than `I`, `L`, `O` and `U`. An already occupied slot fails the build. These checks ensure every permitted character occurs exactly once. Changing the order changes the stored positions.

The deployed decoder maps `O` to `0` and both `I` and `L` to `1`. Gaps and out-of-range addresses return `-1`. The build produces a single 216-byte array window with a 44-byte header and 43 signed 32-bit cells. Only the constant, the decoder and a specialized read remain. The two initializer loops consume 75 build visits and zero runtime visits.

## Try the decoder

From the checkout root, package the library and client together. A call with `Z` returns `"31"`.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/fastid-array.XXXXXXXX)
series=Experiments/ArrayExamples/Series.gv
client=examples/fastid/array/Alphabet.gv
./give package --const-iterations 75 "$series" "$client" > "$work/direct.json"
printf '%s\n' '{"id":"z","entry":"Incursa.FastDigits.Digit","args":["Z"]}' |
    ./give serve "$work/direct.json" --checked --iteration-limit 0
```

To pin the template library, copy its source and give the pack command a sibling project file. This SHA-256 identifies the exact `give.module.v13` artifact, including its source text. Review any changes before accepting a new pin.

```sh
cp "$series" "$work/Series.gv"
printf '%s\n' '{"schema":"give.project.v3","source":"Series.gv"}' > "$work/Series.gv.json"
./give pack Collections "$work/Series.gv" > "$work/series.json"
pin=d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335
./give package --module "$work/series.json" "$pin" "$client" > "$work/pinned.json"
cmp "$work/direct.json" "$work/pinned.json"
```

## Reproduce the checks

Run `python3 -B Experiments/FastId/array.py --types ../types` with .NET 10 and a local Incursa Types checkout containing the [oracle revision](../../../Experiments/FastId/compare.py). The script reads four C# sources at that revision and builds a temporary reference program. It leaves the Types checkout untouched.

The [checks](../../../Experiments/FastId/array.py) compare direct and pinned packages byte for byte, reconstruct the expected column independently and round-trip the full and typed services through GML columns. They compare 4,609 service requests and 3,888 typed requests with C# in checked and four-worker modes. Additional controls reverse the alphabet, reject invalid alphabets and stale pins, and edit the imported update and read bodies separately. A temporary route exercises the same builder with runtime inputs, including failures and the 74/75 visit boundary. The comparisons cover these finite cases.
