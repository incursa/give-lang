# Wasm pair and request benchmark

This synthetic experiment asks when two independent CPU calls justify worker dispatch. It uses the real [computation plan](../../Experiments/Computation/Plan.cs), [PlanWasm](../../Experiments/PlanWasm/README.md) and [PlanBrowser](../../Experiments/PlanBrowser/README.md). The benchmark owns a separate typed Wasm loop and dispatch policy. There is no new compiler lowering or production scheduler.

## Run

From the repository root with the .NET 10 SDK and a current Node release, run `sh Benchmarks/Wasm/run.sh`. This builds with one MSBuild job, emits the plan and module, runs correctness checks, measures warm samples and writes `tmp/wasm/node.json`. Node 25 was tested. No npm dependency is needed for Node.

- `sh Benchmarks/Wasm/run.sh --check` verifies every case once and writes `node-check.json`. Disregard its timings.
- `sh Benchmarks/Wasm/run.sh --browser` also runs the same suite in offline Chromium. It needs Playwright resolvable by Node and a local Chromium installation. Set `CHROMIUM` to override the executable. Results go to `tmp/wasm/chromium.json`.
- After building, `node Benchmarks/Wasm/run.cjs --one request auto` runs a checked, five-pair payload in one Node process. Use `raw`, `pair` or `request` and any mode below.
- With the shared [harness](../Harness/run.py), run `sh Benchmarks/Wasm/harness.sh "$(git rev-parse HEAD)"` after building. This records four separate `tmp/wasm/cold-*.json` reports. Set `HARNESS` to another local copy of the harness if needed. The first launch warms the system and five fresh processes are measured for each variant. Each process handles five pairs and checks every sum. Its wall time includes Node startup, imports, reading the generated files, module initialization, worker startup when used, output and exit. It excludes the .NET build.

## Work and boundaries

Each arm repeats the same unsigned 32-bit xorshift recurrence with shifts left 13, logical right 17 and left 5. It uses a separate XOR after each shift. With 8,000,000 rounds per seed the fixed results are 123456789 → 2190678960 and 987654321 → 728102442. Their sum modulo 2³² is **2918781402**, represented as **−1376185894** in signed i32. An independent JavaScript loop checks both seeds and boundary values in each worker and inline. Each measured pair must match its oracle. The Wasm loop receives runtime inputs. The benchmark consumes both results through the emitted add.

| Case | Timed work |
| --- | --- |
| A · `raw` | Same two typed Wasm kernels, explicit dispatch for workers and a direct call to the compiled Pair add. This control bypasses plan interpretation. |
| B · `pair` | Complete numeric export through `runPlan`. It includes plan snapshot, preflight, module instantiation, provider calls, join, trace and drain. |
| B · `request` | Whole synthetic request. Adds text arguments, parsing, branch choice, helper expansion, signed text formatting and result conversion. |

[Pair.msf](Pair.msf) expresses dependencies. [kernel.js](kernel.js) emits an import-free `(i32, i32) -> i32` Wasm loop because this source profile lacks loops and the required bitwise operations. The benchmark uses the asynchronous `read` binding for `host.Spin` because the current pure host ABI requires synchronous return. There is no I/O in that provider. The standard PlanWasm backend emits the i32 join. Only the A control forks explicitly. In B, the existing JS plan scheduler discovers both calls, evaluates the selected arm and joins the returned promises. A separate one-arm probe passes invalid right-hand text to ensure the unused parse and second kernel stay dormant.

## Policy and evidence

- `inline` runs on the calling thread. `workers` sends the two jobs to distinct resident Node worker threads or Web Workers. `worker1` queues both on one worker for the 8M control.
- `auto` applies a fixed benchmark-local cutoff to each demanded call. Fewer than 100,000 rounds stay inline. Larger calls and exactly 100,000 use the two-worker path. The cutoff was chosen before measurement. It is a simple policy for this pair, without online calibration or general graph partitioning. Only scalar job messages and results cross the boundary after module setup.
- Warm measurements keep two initialized workers available. Each size uses two warmup passes and seven recorded passes, rotating the order of cases. Rows include repetition counts, raw batch milliseconds and the median per pair. Small cases use larger batches to reduce timer error. The A inline loop avoids a promise per pair. All rows include result validation. The B rows pay the adapter's per-call plan validation and module setup each time.
- Separate untimed diagnostic runs record events, starts, skips, worker IDs, interval overlap and thread CPU time when available. A CPU-to-wall ratio materially above one for the two busy threads supports physical parallelism. Browser interval overlap by itself only establishes overlapping elapsed intervals. Contention, timer resolution, process startup and JIT tiering affect these observations. No speed ratio is a correctness criterion.

### Exploratory example

On one Apple M4 Pro under shared load, the Node 25.2.1 warm 8M pair took 24.01 ms inline and 12.34 ms with automatic dispatch in A. The full request took 24.52 ms inline, 24.00 ms queued on one worker and 12.50 ms with automatic dispatch. The two-worker request probes used 1.88–1.97 worker CPU milliseconds per elapsed millisecond, versus 0.98 with one worker. Chromium 149 produced 24.6 and 12.4 ms for the inline and automatic requests. At 1,000 rounds, forcing workers raised Node request latency from 44 to 68 microseconds. These are local measurements under contention. They establish neither a universal crossover nor an advantage over native code.

## Provenance

The pair specification and seeds come from this project's synthetic comparison. The source, hand-encoded Wasm loop, JS orchestration and fixtures were written for this repository. No external data, vendored implementation or upstream benchmark result is included. Optional browser tests use the locally installed Playwright and Chromium tools under their respective licenses.
