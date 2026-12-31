# Completed-provider sequence experiment

The isolated sequence edit reduced Give's median time in all four rows by 14.8–22.6%. **Every row remains above 1.10× direct C#.** This is exploratory evidence from a loaded workstation. Evaluate the remaining provider boundary separately. Do not infer remote-service latency, percentiles, parallel scaling, a general regression or a portfolio result.

[Historical workload](../MatchedNext/Service/Protocol.md) · [Baseline](README.md) · [Predeclared schedule](Repeat.md) · [Baseline raw](evidence/slot02/baseline.json.gz) · [Candidate raw](evidence/slot02/candidate.json.gz) · [Load](evidence/slot02/load.json)

| Mix | Mode | Give ns, baseline → edit | Give change | C# ns, baseline → edit | Give/C# A, B baseline | Give/C# A, B edit | Ratio median before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Rare | JIT | 67.00 → 57.09 | −14.8% | 16.09 → 15.92 | 4.091, 4.238 | 3.577, 3.595 | 4.164 → 3.586 |
| Rare | Native AOT | 45.89 → 36.90 | −19.6% | 16.57 → 16.79 | 2.746, 2.793 | 2.170, 2.224 | 2.769 → 2.197 |
| Dense | JIT | 130.53 → 101.06 | −22.6% | 46.29 → 44.23 | 2.805, 2.835 | 2.316, 2.255 | 2.820 → 2.285 |
| Dense | Native AOT | 100.38 → 78.84 | −21.5% | 42.56 → 41.84 | 2.355, 2.362 | 1.879, 1.890 | 2.359 → 1.884 |

Each arm time is the median of its two pass medians, in ns per request. The final column uses the median of the two pass ratios. Every Give arm improved by over 10% in both passes. The C# arm medians changed between −4.44% and +1.35%. Neither revision showed an A/B ratio shift above 10% or a split at the target. All four comparisons have at least one arm with a range above 10% of its median. See replay output for all flags and ranges. Idle CPU was 69.89% on the first host snapshot and 72.37% on the second. The prior baseline slot is retained separately.

All measured provider tasks were complete. Both builds and arms allocated 13.5 managed bytes per request in rare and 202.5 in dense. Rare skips 1,920 of 2,048 downstream reads and publications. Dense skips 128. The untimed control suite matched all error prefixes, pre-cancellation, denied read suppression, held lookup, independent and serial admissions, and 18 additional Directory/Balance cases. The paired run adds no time claims for any held or parallel work.

## Identity and route

The baseline reused the complete pinned b100aebbecf4087dd3efb3c330590678d808e6d5 build. The candidate was a new private extraction of that same archive plus only the unsigned seq.patch, SHA-256 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. The driver records the base revision and patch hash together in a composite identifier with signed=false. The source delta belongs to the implementation owner. The benchmark delta contains no compiler edits.

Both inspections are identical, with async-sequence selected for sequential-int32 and three callback resume sites. In the edit a completed provider can continue inside Advance. The runtime also checks successful completion before awaiting in its loop and callback wrapper. The callback still crosses an isolated asynchronous boundary. This paired observation does not isolate any one of these changes. The C# driver source and callbacks are fixed, though the rebuilt driver and AOT image have different hashes. Runtime and generated library hashes are in the bundles.

| Artifact | Baseline SHA-256 | Candidate SHA-256 |
| --- | --- | --- |
| Quoting.dll | d83009fc2875577e2855f5ee4829fd93162d6f851d91c565a809054b8e67080d | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 |
| Monad.Runtime.dll | 2a05a11c720860d23e77d56bf06e8352e2240e895ea5c5bc61ec4623fab34f12 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |

## Replay

~~~sh
python3 -B Benchmarks/ServiceFollowup/slot02.py
~~~

This checks the gzip pins, original baseline binaries, neutral host and work controls, exact overlay identity, UTC launch order and the underlying oracle. The paired wrapper adapted the original signed-revision check to require the exact requested overlay and identify it explicitly. Scheduling and validation remained unchanged. Both 36-launch preflights ran before baseline A, candidate A, candidate B and baseline B. The shared host lock covered load checks, validation and all launches. All 72 driver checks and 32 timing launches passed. Every timing launch includes a separate first traversal, three warmups and nine measured batches. All 288 measured observations were retained. No retries or automatic repeats.
