# Preview measurement protocol

Apply the [predeclared matrix](../../Experiments/DeveloperPreview/Matrix.md). The starting revision is `8c23050fee40cbcdc9744336b7badf5eb8dc5639`. Keep the existing four lab protocols and their clocks intact. The first development pass used `0b48315`. Repeat on clean release sources and re-run the baseline. New paths below have no historical denominator. All timing drivers run serially on the same machine. Use Release and .NET 10.0.16 for matched deployed binaries. Keep input generation and verification outside measured computation. Record the actual SDK, runtime and hardware. Numbers are machine-local.

## Existing workloads

Rebuild from exact `git archive` tarballs using [capture.py](capture.py). This supplies the archive's verified revision to two historical scripts whose original labels were fixed. The historical implementations, source checks, data and workload validators remain in each archive. Verify each result against its own source before comparison. Compare the same engine across revisions with [Scorecard](../Scorecard/). Compare the same revision across engines only at a common clock. Separately replay the validated applications using [resources.py](resources.py) to collect child CPU and peak resident memory with `wait4`. The resource replay retains one excluded block and nine checked launches per engine. The original process clocks remain authoritative for elapsed time. A fresh process includes runtime state, input handling and output. RSS is the OS-reported maximum per child, not aggregate memory across separate tools.

Investigate increases above 10% by comparing repeats with reversed order, inspecting matched work and checking generated artifacts. Mark noisy series when sample CV exceeds 10% or the range exceeds 25% of the median. External references may vary independently of Give. Distinguish a repeated external shortfall from a same-deployment regression.

## New applications

1. **Period domain.** One pinned `Incursa.Time` library and one intersection plan. Use 2,048 rows per deterministic case, one entirely valid and one with contract failures interleaved. Include touching and empty intervals, both calendar endpoints and values outside the range. Verify every row's status and tick result using a Python interval oracle. Time repeated passes over preloaded values. CIL and handwritten C# use the same integer-array signature and measurement host on JIT and separately on Native AOT. Wasm and compiled C Wasm use the same Node host, four i64 arguments and an i32 status plus i64 payload. A native C comparison uses the same domain data. Checked and proof-guided plan execution use owned record inputs. Report nanoseconds per query and raw counts, with at least nine observed samples after warm-up. Keep the runtime cost of owned inputs distinct from generated calls.
2. **Process launch.** Launch production CSV executables with the same first row on a warm filesystem. Capture launch to the first complete result, whole process time, CPU and peak resident memory. Collect at least 100 launches per measured arm for p95. Verify status, payload and successful termination. Compare a 2,048-row CSV process separately. Record installed bytes separately from working memory.
3. **Service.** Use the four-entry service with the same pinned library. Drive independent bookings at worker limits 1, 4 and 8 with one shared ordered publication resource. Verify every correlated answer, permitted callback, cancellation, receipt value and unique contiguous publication sequence. Include a handwritten comparison inside the same benchmark host with identical admission and publication rules. Separate saturated throughput from a fixed-rate request stream with matching load and errors. Include CPU, wall time and peak memory. Use 1,024 warm requests per process. Record nine 8,192-request saturated trials per arm after an excluded trial. A pilot found substantial variation in client scheduling delay. Record three independent processes per latency arm, each scheduled for 2,048 requests at 1,000/s. Measure from the intended send time to receipt of a complete response, including scheduling delay and backpressure. Keep launch delay per request and report send-to-response separately. Retain all requests including cancellations and typed failures. CPU and RSS cover each entire process including warm-up. The saturated throughput clock covers the measured requests only.
4. **Demand.** Measure the original jq-compatible full and prefix cases. Count logical decoder calls separately from bytes obtained by the source and record the allowed read-ahead. Feed 16,384, 262,144 and 4,194,304 dense rows from the existing Jq generator to the plan interpreter at one and four workers. Check each sum against the Python oracle. Measure bytes returned by a file stream with its own buffering disabled. OS cache fills are outside this boundary. The prefix gets one 16 KiB read and must skip a malformed record immediately after its tenth survivor. The full scan must detect it at the exact byte. Full waves hold at most one 1 MiB block per worker plus one shared scratch block. Report the peak number of returned bytes awaiting a decoder, peak process RSS and cumulative managed allocation separately. Instrumentation is outside the timed lab. Keep per-request optional provider and publication counts.
5. **Editing.** Use [the tariff generator](Project/) with 100,000 lines, 50 files, 800 bodies and 100 entries. Cold frontend includes source reads through verified in-memory package. Record serialization separately. Warm edits in the compiler and the live LSP each have four excluded edits and 100 observed samples per phase. Check selective invalidation, failed edit recovery, cross-file completions and diagnostic positions. No native linking is required for this package.
6. **Parallel scaling.** Reuse the N12 depth-three ScoreCapture binaries and results oracle. Test one, four and eight workers in random order for BOTS OpenMP, emitted CIL JIT and Native AOT. Exclude one complete block and keep nine. Use the median search-region speedup against the identical one-worker implementation. Whole-process CPU divided by process wall approximates effective occupied cores. Divide that value by worker count for utilization. Estimate effective serial fraction from speedup S and workers p using (1/S − 1/p)/(1 − 1/p). This includes scheduling, contention and hardware effects. No CPU affinity is imposed.
7. **Service attribution.** Compare each entry in a single occupied worker by calling the retained runner with owned arguments. Use the handwritten control, the checked evaluator and the proof-guided evaluator. Use the same effect domain and cancellation policies as the framed service. Count acknowledged publication and faults and measure thread allocation per request. This diagnostic excludes JSON, pipes, the worker queue and output. Keep these data separate from response time and service throughput.

8. **Additional controls.** Run [the paired CPU workload](../compare.py) in five shuffled blocks of eleven warm samples with the two logical processors and disabled tiering of the original protocol. Include the locked Rust/Rayon variants offline. Compare emitted serial and automatic CIL to direct C# with one worker, and automatic CIL to parallel C# with two workers. Fused loops and different dispatch boundaries are controls. Run both [Jq](../Jq/) process modes over all five fixtures with nine trials and its semantic checks, then two independent [StageProbe](../StageProbe/) processes of six alternating pairs each. Stage clocks retain the original runtime policy. Use [Ninja](../Ninja/) with nine fresh histories at each job limit, both graphs and their negative controls. The Give in-memory replay checks the single-output history's actions and decisions without a comparable elapsed-time clock. The multi-output history exposes partial writes, while Give commits a result group together. These have different semantics.

Group matched ratios by family before applying [the North Star](../../NORTH_STAR.md#5-what-good-performance-means). Use one vote per family and publish excluded rows. Fewer than five eligible independent families permit only individual observations. Process controls with different startup paths, implementations of parsing, partitioning or extra work are descriptive. No measurement can excuse a difference in permitted work or results.

## Follow-up diagnostics

These checks explain two large process differences in the preview captures. Keep the original measurements in the comparison. The extra cases are diagnostic and have no new family votes. [The driver](diagnose.py) reuses the exact deployed preview executables and the original one-processor runtime policy, validates each launch including the discarded block, and shuffles nine other blocks independently for each of A and B.

- **Dense.** Change the length of the record file to one pair, the original 65,536 pairs or 64 copies of the original file. The Python oracle recalculates the ordered 32-bit digest at all three lengths. File reads, process startup and exit remain timed. A shrinking ratio as work increases is evidence of a fixed component. It cannot by itself distinguish file I/O, runtime initialization and code generation.
- **UTS.** Use the exact T1 and T3 cases at one worker. In a separate build of each host change only the branching selection from `Engine.MonadCil` to the existing `Engine.CSharp`. Retain the managed search stack, hash calls, draw function, checksum, runtime, JIT or AOT policy and console output. Check the node, leaf, depth and checksum totals for every run. This separates the emitted branch cost from the rest of the managed traversal. The stock native DFS uses a different implementation of hashing and search.

After the four captures in [the guide](README.md), from the same shell, run the following to preserve the diagnostic samples. Use a new destination for each build.

```sh
for arm in preview-a preview-b; do
    python3 -B Benchmarks/Preview/diagnose.py "$arm" "$work/$arm" "$work/control-$arm" "$work/evidence"
done
```

The empty-stage repeat addresses the noise floor when no records are present. [The driver](empty_stage.py) verifies the source plan and inputs against the original StageProbe hashes, then calls the [same generated operation](EmptyStage.cs) in nine fresh processes per arm, alternating the four-arm order. It checks the emitted image and a reduction that must return zero without calling the decoder. Use the median of each process's nine post-warm-up batch averages, then the median over processes. Time, counts and allocations for all batches stay in the capture.

```sh
python3 -B Benchmarks/Preview/empty_stage.py "$work/evidence" "$work/empty-replay" \
    --baseline-a "$work/baseline-a" --baseline-b "$work/baseline-b" \
    --preview-a "$work/preview-a" --preview-b "$work/preview-b"
```

## Broader historical survey

The [survey series](../Survey/Series.md) predates the Preview. It covers additional compiler, scheduler, access, pipeline and native experiments with its own sample minima and boundaries. Keep the historical metrics separate from the primary timing comparisons. The historical comparator requires matching driver, host, input digest and work digest. A median time or memory increase above 10% in both runs is a lead even when ranges overlap or dispersion is high. Inspect the samples and repeat the affected case in isolation before attributing a regression. The CLI preserves CompilerBench, AsyncBench and ClrBench as their original text reports. It never synthesizes per-iteration samples from summaries.

The [public survey files](evidence/survey/) use the `-public.json.gz` suffix and a separate `give.preview.survey-public.v1` seal. Each retains the original 585 series outside Task Bench, 52 command records and the digests for those series and the three summary reports. The public copies omit Task Bench samples, related commands and unused evidence digests. Run `python3 -B Benchmarks/Preview/survey.py` to verify and compare them offline. Keep complete local captures in a separate directory.

Run serially after the primary measurements. In addition to the campaign inputs, `SURVEY_CACHE` must hold the [survey tools and fixtures](../Survey/stage.py), including the local Task Bench assets. `UTS_ZIP` is the same UTS archive used for the initial measurements. This command uses the complete .NET cache from `LAB_CACHE` if the historical cache lacks the arm64 host pack. Use the same tarballs and unmodified survey scripts as the campaign. Retain each workspace for re-verification against the original measurements.

```sh
root="$PWD"
capture_give_survey() (
    set -eu
    out="$work/survey-$2"
    mkdir "$out"
    tar -xf "$work/$1.tar" -C "$out"
    cd "$out"
    python3 -B Benchmarks/Survey/stage.py "$SURVEY_CACHE"
    cp "$UTS_ZIP" tmp/uts-benchmark-code.zip
    for cache in native-aot-packages dedup-aot-cache; do
        pack=microsoft.netcore.app.host.osx-arm64
        if test ! -d "tmp/$cache/$pack"; then
            cp -R "$LAB_CACHE/native-aot-packages/$pack" "tmp/$cache/"
        fi
    done
    python3 -B -c '
import fcntl, subprocess, sys
with open(sys.argv[1], "a") as lock:
    fcntl.flock(lock, fcntl.LOCK_EX)
    subprocess.run(["sh", "Benchmarks/Survey/baseline.sh", *sys.argv[2:]], check=True)
' "$work/measure.lock" "$3" "$work/$1.tar"
    cd "$root"
    python3 -B Benchmarks/Preview/survey.py --evidence "$work/evidence" --save "$2" --workspace "$out"
)
capture_give_survey base baseline-a 8c23050
capture_give_survey new preview-a de28bc6
capture_give_survey new preview-b de28bc6
capture_give_survey base baseline-b 8c23050
python3 -B Benchmarks/Preview/survey.py --evidence "$work/evidence" --json "$work/survey.json"
```

[Survey replay](survey.py) rehashes each command's underlying observations with the [history tool](../History/history.py) before compression. Offline replay needs the four saved captures and the original campaign manifests. It validates each series, its seal, revision, host, driver identity and successful commands. A complete local capture must have 717 series and 57 commands. Replay rejects a mix of complete and public captures. Individual cases retain their sample vectors, clocks, worker limits, work and eligibility. The resulting JSON identifies the subset and exposes each comparison and any repeated increase.

### Scan and copy retest

[Replay the short series](survey_repeat.py) using those same four survey directories. The driver locks the lab during acquisition and checks the original raw observations against each sealed series. It hashes the frames, executable, record library, runtime and generated pipeline before and after the experiment. For each run it starts 17 fresh processes for each of two workloads. It alternates the four-arm order with its reverse. The frame scan invokes the captured SegmentHost in kernel mode at one logical processor. Every iteration must return all 42 pairs in order and allocate exactly as many managed bytes as the corresponding survey iteration. Take the median of six times after two warm-ups per process.

The second workload compiles one [callback host](ByteCopy.cs) against the baseline and runs that same DLL with each captured runtime at two logical processors. It regenerates the original 3,145,901 input bytes, verifies their hash and copies 4 KiB, 96 KiB and 1 MiB prefixes. After one warm-up call, verify the entire copied prefix, distinct array identity and single-call allocation. The Python checker generates the expected prefix independently and checks the digest. Each timing block calls the original private-copy operation 16 times as often as one survey observation. Check the sum of the returned final bytes in every block. Record total thread allocation and generation 2 collection counts separately. Report the allocation range and median per copy across the 153 measured blocks for each arm and length. A block containing a collection can record more bytes than multiplying one isolated copy by its iteration count. For each length take the median ns/copy of nine measured blocks after two warm-ups. Both workloads use disabled tiering. The per-arm values are medians of the 17 process medians. These retests assess repeatability and do not replace the original observations.

```sh
python3 -B Benchmarks/Preview/survey_repeat.py --evidence "$work/evidence" \
    --scratch "$work/survey-repeat" --baseline-a "$work/survey-baseline-a" \
    --preview-a "$work/survey-preview-a" --preview-b "$work/survey-preview-b" \
    --baseline-b "$work/survey-baseline-b" --json "$work/survey-repeat.json"
```

## Separate comparison of the later integer emitter

[The Dense driver](retest_dense.py) compares the exact `de28bc6` deployments with `9a1694fb9fb52355dc7dfbd3e2010707e934e498`. It requires byte-identical plans, matching API and runtime and unchanged benchmark sources. It copies each original JIT deployment and replaces precisely `NativeRules.dll`. Native AOT is republished using the same project, cache, target and settings with the DLL from that build. The capture checks that both deployments consume the same library and runtime. The command acquires the lab's `measure.lock` while building and measuring. Keep other workloads idle.

```sh
git archive -o "$work/emitter.tar" 9a1694fb9fb52355dc7dfbd3e2010707e934e498
for arm in preview-a preview-b; do
    python3 -B Benchmarks/Preview/retest_dense.py "$arm" "$work/emitter.tar" \
        "$work/$arm" "$work/emitter-$arm" "$work/evidence"
done
python3 -B Benchmarks/Preview/diagnostics.py --evidence "$work/evidence" --json "$work/diagnostics.json"
```

Each run shuffles all five implementations at all three lengths in each of ten blocks. The first block is excluded. All 150 launches per run must return the expected row count and ordered digest, including warm-ups. The same one-processor, no-tiering policy and the original C++ binary apply. The whole-process clock includes startup, file reads and output. [Offline checks](diagnostics.py) reproduce the medians and verify matching plans, library hashes, runtime inputs, workload bytes, sample counts and order. These results stand apart from the original scorecard and carry no new target vote.

### One-pair Native AOT retest

Keep the same executables and first record. The one-pair clock had only nine samples and gave a borderline change in one comparison. For each capture, the following reruns exactly that case through the same driver. Verify the binaries, plan, input, answer, environment, CPU, peak RSS and order. Exclude four pairs per capture. Run 100 more paired launches per capture. Alternate the first process of each pair and start B in the opposite order. Report the median and the 95th order statistic of each 100. These times run from launch to exit.

```sh
for arm in preview-a preview-b; do
    python3 -B Benchmarks/Preview/retest_dense.py --startup "$arm" "$work/emitter.tar" \
        "$work/$arm" "$work/emitter-$arm" "$work/evidence"
done
python3 -B Benchmarks/Preview/diagnostics.py --evidence "$work/evidence" --json "$work/with-startup.json"
```

## Recheck after integration

Repeat the [four campaigns](README.md#capture-the-same-comparison-again) using `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d` for the second archive. Preserve the original campaign separately. Recheck all 118 time comparisons, all 80 peak RSS comparisons and every supplementary metric for a change greater than 10% in both directions of acquisition.

The longer [empty-stage and external-process checks](release_repeat.py) reuse the retained binaries and inputs from these four campaigns. For each arm run nine new single-processor .NET processes, reversing arm order on alternate rounds. In each process alternate the order of the full and Take(10) empty sums under interpretation and generated CIL. Exclude four warmup rounds and keep nine. Each block checks all 65,536 answers. Check the no-decode control, image identities and per-call thread allocations. Compare medians across process medians. For the unchanged external jq executable, query and 262,144-row 1% input, alternate forward and reversed arm order for one excluded and 33 measured rounds. Use the original driver, process wall and child CPU clocks, validating the sum in every run. Neither probe replaces the original readings.

## Period after checked lowering

Compare `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d` with `a31816c69d1979dd9f97f5bef69b7f4a972c8f0a` using [the unchanged domain driver](Domain/measure.py). This tests whether the compiler changes measured on [five other numeric problems](../MatchedDelta/) help the separately packaged Period library. Keep the five-problem set intact. Build from each fresh archive once and reuse those deployments in the order old, new, new, old. Require equal library, plan, inputs, runtime, controls and toolchain. Verify the current DLL and Wasm against `b43f9c7` separately. Preserve all steady measurements, allocation, CSV startup, whole process time, CPU, RSS and installed bytes, with the original statistics and noise flags. Check for increases over 10% in both orderings. Use fresh references within each run for the target ratios. A timing observation on a shared host cannot identify the cause of a small difference.
