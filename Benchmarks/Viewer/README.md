# CPU trace explorer

Build a standalone local HTML file with Python 3. The viewer has no server, external assets, telemetry, or runtime dependencies.

```sh
python3 Benchmarks/Viewer/build.py tmp/scheduler-trace.json -o tmp/viewer.html
```

Open `tmp/viewer.html` in a browser. Select a graph node or worker bar to see its timing and neighbors. The slider and arrows step through distinct observed timestamps. **Tasks** lists intervals too short to distinguish visually. Use **Load trace** or drop files to add recordings to the selector. A build without trace arguments starts empty. Each embedded file includes its full JSON contents and basename. Only bundle evidence suitable for the intended audience.

## Collect real traces

From the integrated repository root with the .NET 10 SDK, build the scheduler and the adaptive CPU emitter. The original benchmark snapshot without CPU tracing cannot produce the second input.

```sh
mkdir -p tmp
dotnet build Benchmarks/Scheduler -c Release -m:1
dotnet Benchmarks/Scheduler/bin/Release/net10.0/Monad.Scheduler.dll --trace > tmp/scheduler-trace.json
dotnet build Benchmarks/Cpu -c Release -m:1
dotnet Benchmarks/Cpu/bin/Release/net10.0/Cpu.dll --variant auto --trace --workers 2 --rounds 8000000 --repeat 5 > tmp/cpu-a.json
python3 Benchmarks/Viewer/build.py tmp/scheduler-trace.json tmp/cpu-a.json -o tmp/viewer.html
```

- **B · Whole application.** The [scheduler](../Scheduler/Workloads.cs) skew case is a synthetic host-constructed DAG with measured timings. Its C# scheduler controls the worker limit and skips work outside the demanded closure. The graph includes a long branch and a second branch that forks and rejoins. The trace merges input edges and successful-completion requirements into `deps`. It cannot distinguish those two edge kinds.
- **A · Matched kernels.** [Pair.msf](../Cpu/Rules/Pair.msf) supplies two calls and an addition. The C# host supplies the integer kernel, seeds and worker budget. The emitted adaptive site and runtime decide whether to fork. The trace covers observed operand regions across the recorded repetitions. The optional probe and separate sample medians use different timing windows. A region ending says nothing about a return value.

## What the viewer computes

[model.js](model.js) accepts `monad.scheduler.trace.v1` with 1–256 slots, `monadsharp.cpu-a.v1` with `trace.events`, raw CPU event arrays, or an object with `events`, optional `name`, `track`, `workers` and `elapsedNs`. Up to 8,192 CPU boundary events and 16 MiB per file are supported. Record shorter runs for larger inputs. Event times must share one origin and use nonnegative safe integer nanoseconds. The end of the axis defaults to the last observation if elapsed time is unknown.

- The sweep combines simultaneous changes. At time *t*, available includes tasks with `ready ≤ t < end`. Running counts `start ≤ t < end`. Waiting counts ready tasks that have yet to start. Counts are independent of the minimum visible bar width. The inspector shows rounded times with exact nanoseconds in tooltips.
- Logical scheduler worker 0 is the caller. A lane can be reused across threads. Flat CPU events use managed thread IDs. Neither establishes physical core usage. Missing readiness, skipped-work counts, dependencies or incomplete intervals produce unknown metrics. Overlapping inclusive regions on one thread disable aggregate running and work totals.
- Critical path uses topological dynamic programming on recorded dependencies with observed durations as weights. One tied witness is highlighted. Skips and blocked or abandoned nodes contribute no work. Queue delays are excluded. Unknown dependencies or incomplete execution timings disable the estimate. Graph rows show layout, not time. Long edges run above intermediate columns.
- Time with ready work and spare capacity counts the union of intervals where available exceeds running and running is below the supplied limit. It includes dispatch, synchronization and policy delays. Lock waits, idle-worker requests, donations, preemption and guaranteed speedup cannot be inferred. Traced runs under contention are exploratory.

## Check the viewer

```sh
node Benchmarks/Viewer/test.cjs
npm install --prefix tmp/ui-tests --ignore-scripts --no-audit --no-fund playwright@1.58.2
export NODE_PATH="$PWD/tmp/ui-tests/node_modules"
export PLAYWRIGHT_BROWSERS_PATH="$PWD/tmp/ui-tests/browsers"
node tmp/ui-tests/node_modules/playwright/cli.js install chromium
node Benchmarks/Viewer/test.cjs tmp/scheduler-trace.json
```

The first command runs deterministic model checks on small hand-written fixtures. The last uses an offline Playwright context with local file URLs and the real scheduler example. It checks controls, graph selection, narrow layout, literal text handling, malformed input, and loading a partial event trace. Test fixtures are generated under `tmp/`. The browser test expects the ten-slot skew recording. [Playwright](https://github.com/microsoft/playwright) is an Apache-2.0 test dependency. No third-party code or sample data is bundled with the viewer sources. The example commands use only this repository's generated workloads.
