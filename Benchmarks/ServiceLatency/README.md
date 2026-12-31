# Local services with completed and held providers

Run the [predeclared seven cases](../ServiceFollowup/LatencyProtocol.md) separately from historical Quote. The baseline is signed b100aebbecf4087dd3efb3c330590678d808e6d5. The second build adds only the unsigned seq.patch SHA-256 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. The build pins record the original archive and an ordered list of applied overlays. The implementation owner supplies the overlay. The input is the original 2,048 ascending little-endian request IDs from MatchedMore. All C# reference methods are extracted verbatim from the two original drivers. The generated methods, references and same providers share one executable per build and deployment.

| Mode | Calls per request | What the driver requires before release |
| --- | --- | --- |
| quote-skip | Gate | Immediate denial, no lookup or publication |
| quote-ready | Gate, lookup, publish | Immediate receipt |
| quote-held | Gate, lookup, publish | Lookup pending, publication absent |
| directory-cached | Resolve, fetch, badge | Completed, three dependent reads |
| directory-held | Resolve, fetch, badge | Resolve pending, fetch and badge absent |
| balance-cached | Asset, offset | Completed, two independent reads |
| balance-held | Asset, offset | Asset pending, offset admitted and completed |

One incomplete task per held request is confirmed at both the provider and caller. The driver releases it inline exactly once and consumes the response before the next request. This confirms actual suspension at the service boundary. It models neither remote delay nor a required thread switch. Quote and Directory select async-sequence. Balance selects async-frame because of independent admissions. Balance is a control for other movement. It cannot attribute a change to the sequence implementation.

## Exact schedule

Each of 12 blocks visits all 14 case and deployment combinations. One Python Random(3102) generator draws a full permutation via sample on each odd block from CASES in table order crossed with JIT then AOT. Each even block reverses the preceding block, including build and arm order. Odd order per cell is baseline Give, baseline C#, candidate Give, candidate C#. All 672 launches are fresh and serial. Since arm and build order both reverse, the order groups cannot identify separate order effects. Record two top samples before and after every block under one shared lock. Store the first traversal, four warmups checked for identical work, 16 batches of 8,192 requests, then 2,048 individual durations and 2,048 empty timestamp pairs per launch. Warmups have no separate timer. Timing starts after setup and excludes process start. The batch includes all callbacks and response consumption, counters and checksum. Individual latency ends immediately after consuming the response, before hashing it. CPU deltas include timestamp overhead. Allocation covers managed bytes across the process. Darwin arm64 getrusage reports microseconds. The CPU threshold uses that reporting unit, which may be finer than actual update frequency. Include GC and host activity.

Report process-level min, median and max per arm. Per-process batch time is the median batch mean. Throughput uses total batch requests divided by total batch seconds. Pair within block for Give/C# and candidate/baseline. The interval uses the third and tenth sorted ratios. Odd and even medians expose order sensitivity. A clock flag means at least one process had a median request below ten times its median empty pair. CPU ratios are omitted for comparisons with fewer than 100 total CPU ticks in a contributing process. No timing pilot, rerun after a failure, concurrent jobs, historical pooling, or tail claim.

## Checks and capture

Follow the [offline build](../ServiceFollowup/README.md) in two private extractions with the pinned packs. Use the same original archive when pinning both, and apply the single overlay to the second extraction before compiling. Run build.sh, controls.sh, extra.py and capture.py pin from ServiceFollowup for each work directory. This includes failure and cancellation checks. Build the two latency deployments for each work directory, then freeze from the baseline tree. Use absolute paths below. The hold path names the active coordinator reservation.

~~~sh
python3 -B Benchmarks/ServiceLatency/test_study.py
sh Benchmarks/ServiceLatency/build.sh "$BASE"
sh Benchmarks/ServiceLatency/build.sh "$AFTER"
python3 -B Benchmarks/ServiceLatency/lab.py --baseline "$BASE" --candidate "$AFTER" --patch "$SEQ" --pins "$PINS"
~~~

This checks all 56 exact callback traces and work digests. Inspect the pins and verify the overlay against the expected digest before requesting the slot. Only after an exclusive grant run the following once with a fresh destination.

~~~sh
python3 -B Benchmarks/ServiceLatency/lab.py --baseline "$BASE" --candidate "$AFTER" --patch "$SEQ" --pins "$PINS" --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
python3 -B Benchmarks/ServiceLatency/lab.py --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~

On failure keep the output directory, including partial rows. A complete run retains per-launch stdout, stderr and return codes, ordered UTC starts, CPU snapshots, input and executable hashes, inspection routes and oracle pins. Replay verifies the archive digest and harness hashes, regenerates launch order, validates every work result, and recalculates the summary without launching either build.
