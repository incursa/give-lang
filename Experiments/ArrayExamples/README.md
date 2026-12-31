# Immutable array acceptance examples

[Series.gv](Series.gv) defines an immutable collection over typed arrays. [Growth.gv](Growth.gv) builds the collection at compile time and runtime. The [language guide](../DeveloperPreview/Language.md#grow-an-immutable-collection) runs both paths with the public CLI. The [FastId decoder](../../examples/fastid/array/README.md) imports this exact library. Each client keeps the array private. The [stock example](../../examples/collections/inventory/grow/README.md) uses the same series to store typed lengths from a separate library. The [meter application](../../examples/collections/readings/README.md) calls a generic helper across two source files and deploys both a scalar display and a service.

[Samples.gv](Samples.gv) builds integer arrays of lengths zero through three, derives a replacement and checks from-end indexing. Assigning through an alias must fail. An out-of-range indexed read is expected to report Bounds, while an out-of-range replacement in a constant must fail the build.

[Series.gv](Series.gv) is one shared source library. Start makes an empty series, Push appends, Change returns a new version and Read provides a caller-selected fallback for negative or excessive indices. The clients choose their own duplicate policies.

* [Tariffs.gv](Tariffs.gv) uses exact string keys and validated Rate elements. Later rows win. Free pickup costs 0 and a missing service returns −1. The LF and CRLF versions of the dock key cost 175 and 140 respectively. Even an overwritten rate in a published constant must satisfy its validator.
* [Legend.gv](Legend.gv) starts with two constant entries and appends two more at runtime. The first label wins for a repeated train symbol. The returned labels preserve LF, CRLF and CR.

[Growth.gv](Growth.gv) carries an array and a series through separate loops. The same series builder runs at build time for lengths 0, 1 and 11 and at runtime for lengths including 2, 8 and 17. It stores consecutive multiples of three, so the checks can verify positions and values independently of size.

## Link a library with private storage

[Samples](Samples.gv) saves the values 0, 7 and 11, then replaces 7 with 9 in a second array. The library exposes `FromEnd` over integers. The caller needs no storage declaration.

After building the [command line tools](../DeveloperPreview/README.md), run these commands at the checkout root. All output goes in a fresh folder.

~~~sh
d=$(mktemp -d)
cp Experiments/ArrayExamples/Samples.gv "$d/"
cat > "$d/Recent.gv" <<'GIVE'
namespace Recent;
import Samples;
public int main(int offset) { return FromEnd(offset); }
GIVE
for name in Samples Recent; do
    printf '{"schema":"give.project.v3","source":"%s.gv"}\n' "$name" > "$d/$name.gv.json"
done
./give pack Samples "$d/Samples.gv" > "$d/Samples.json"
pin=$(shasum -a 256 "$d/Samples.json" | cut -d' ' -f1)
./give link "$d/Samples.json" "$pin" "$d/Recent.gv" > "$d/linked.json"
./give package --module "$d/Samples.json" "$pin" "$d/Recent.gv" > "$d/service.json"
cat > "$d/requests" <<'REQUESTS'
{"id":"last","entry":"Recent.main","args":["1"]}
{"id":"prior","entry":"Recent.main","args":["2"]}
{"id":"past","entry":"Recent.main","args":["4"]}
REQUESTS
./give serve "$d/linked.json" --scalar Recent.main --checked < "$d/requests"
./give serve "$d/service.json" --checked < "$d/requests"
~~~

Both commands return 11 for `last` and 9 for `prior`. The fourth element from the end is outside this three-element array, so `past` fails with `Bounds`. Try substituting `Difference(offset)` in the consumer. The result for 4 becomes −3 because the old array still contains 7.

The [domain checks](../TypesBcl/ArrayDomainProbes/check.py) also exercise a virtual path library with a pinned dependency, private journal state and a client alongside a legacy record array. Old concrete modules keep their original count and validation behavior.

## Run

From the checkout root with .NET 10, run the entire [suite](Program.cs).

~~~sh
dotnet build Experiments/ArrayExamples -c Release -m:2 -nr:false -p:NuGetAudit=false
dotnet Experiments/ArrayExamples/bin/Release/net10.0/ArrayExamples.dll
~~~

For independent checks pass one argument.

| Option | Coverage |
| --- | --- |
| --reference | Concrete Give implementations of the client answers and rate contract. |
| --arrays | Direct integer arrays, versions, bounds and negative cases. |
| --series | Imported generic library, empty and extended integer series, both clients from source and a reread module, and negative cases. |
| --growth | Loop-carried arrays and series, folded and runtime results. |

A successful reference run alone establishes the expected client behavior. The other three runs must pass to demonstrate arrays. Each successful package is serialized, reread and executed with checked and prepared runners. Refusal checks follow the corresponding positive builds so missing grammar cannot satisfy them.
