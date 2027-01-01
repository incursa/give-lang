# Two clients of Give.Collections

[Shipping](Shipping.gv) and [Gauges](Gauges.gv) each import the same [Page source](../../examples/collections/Page.gv). The library supplies a homogeneous eight-field record, lookup and immutable update. Each application supplies its own element types and business rules. Neither requires a provider.

* Shipping.Quote takes a service name. Free pickup costs 0 cents and an unknown service returns −1. The tariff keeps rail at its original 230 cents while train costs 270. A Rate rejects negative prices and nonpositive delivery times.
* Gauges.CorrectedTotal takes a station index and replacement volume. The original eight samples total 33 ml. Replacing the 9 ml sample at station 2 with 4 ml gives 28 ml. An index outside 0 through 7 preserves the original total. Each request starts from the same samples.

## Reproduce

Use .NET 10 and Python 3 from a checkout supporting source template imports and give.module.v12.

~~~sh
dotnet build Experiments/SharedExamples -c Release -m:2 -nr:false -p:NuGetAudit=false
dotnet Experiments/SharedExamples/bin/Release/net10.0/SharedExamples.dll
python3 -B Experiments/SharedExamples/cli.py
~~~

[The API checks](Program.cs) build each client separately and together, reread the model, and compare checked and prepared execution against explicit answers. They compare incremental builds to fresh builds after changing the client, the shared read body, and the shared update body. They also exercise dormant faults, nested validation, missing imports, denied host reads, stale module pins, and inconsistent module metadata.

[The CLI checks](cli.py) package the same clients twice. One build reads three separate source files. The other uses a pinned module built from a byte-for-byte copy of the library with a temporary project manifest. The checks require identical executable bytes and run both packages in both execution modes. To try the two routes interactively, use a fresh temporary directory.

~~~sh
d=$(mktemp -d)
./give package examples/collections/Page.gv Experiments/SharedExamples/Shipping.gv Experiments/SharedExamples/Gauges.gv > "$d/clients.json"
./give serve "$d/clients.json" --checked <<'REQUESTS'
{"id":"free","entry":"Shipping.Quote","args":["pickup"]}
{"id":"miss","entry":"Shipping.Quote","args":["unknown"]}
{"id":"correction","entry":"Gauges.CorrectedTotal","args":["2","4"]}
REQUESTS
~~~

Expect decimal strings 0, −1 and 28 with no host calls. Only the clients expose executable entries. With an adjacent Page.gv.json manifest, repeat the build using the module emitted by this checkout. The test derives a pin from the bytes it just produced. For a distributed library use the independently approved pin.

~~~sh
./give pack Give.Collections examples/collections/Page.gv > "$d/collections.json"
pin=$(shasum -a 256 "$d/collections.json" | cut -d" " -f1)
./give package --module "$d/collections.json" "$pin" Experiments/SharedExamples/Shipping.gv Experiments/SharedExamples/Gauges.gv > "$d/pinned.json"
cmp "$d/clients.json" "$d/pinned.json"
~~~
