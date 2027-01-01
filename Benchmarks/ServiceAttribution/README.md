# Isolating the Quote comparison

[Predeclared contrasts and limits](Protocol.md) · [Matched C#](Matched.cs) · [Adversarial checks](Checks.cs) · [Schedule](contrast.py)

Direct means the historical C# method verbatim. Matched means sequential C# with a compiler-generated async boundary for each admitted provider. It uses the same opt-in trace logic, compiled from the existing source with the class renamed because the runtime writer is internal. Give means the actual emitted Quote on the sequence runtime. Direct omits isolation and the runtime-specific callback checks, so comparisons against Direct include those semantics. No arm measures active tracing. All three use the same delegate-based Job generated from the seven-case driver, restricted to the two completed Quote cases.

The preflight covers 29 scenarios per arm and deployment, including real suspension and cancellation cleanup at each provider, exact errors, context restoration and value-free trace events. The final numeric field on each PASS line is the expected number of events for an isolated provider chain. The direct arm asserts an empty trace and checks that a synchronous context mutation can reach the next callback. The other two arms require isolation and compare every trace field. All twelve successful full traversals check every callback and result against the independent oracle. The measured batches then verify the resulting digest and counts on every traversal.

## Offline use

Prepare the 4386eb4c work directory as in the [seven-case instructions](../ServiceLatency/README.md), including Quote, extra controls and the pinned offline packs. Use that work directory as AFTER. Use the original base plus the specified overlay and the same harness source as the preflight. Supply absolute paths and a fresh pins file.

~~~sh
python3 -B Benchmarks/ServiceAttribution/test_contrast.py
sh Benchmarks/ServiceAttribution/build.sh "$AFTER"
python3 -B Benchmarks/ServiceAttribution/collect.py --work "$AFTER" --patch "$SEQ" --pins "$PINS"
~~~

Only with a new exclusive lab grant, append the reservation, shared absolute lock path and a fresh output directory. Retain every row on failure. Do not launch other processes to collect concurrent timings.

~~~sh
python3 -B Benchmarks/ServiceAttribution/collect.py --work "$AFTER" --patch "$SEQ" --pins "$PINS" --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
python3 -B Benchmarks/ServiceAttribution/collect.py --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~

The summary orders block values chronologically. Order medians follow the six permutations of direct, matched, give. The first three arms' marginal rows use the difference between three-call and one-call times divided by two. The other three rows apply that computation to the additional work of one arm versus another within the same block.
