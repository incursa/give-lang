# CPU-A • two independent integer kernels

Can an ordinary synchronous call to an emitted .NET library use two CPU cores
without a parallel construct in the source? Compare `Pair` and `SerialPair` in
[Rules/Pair.msf](Rules/Pair.msf). Their only source difference is the serial
modifier. The manifest declares one binary pure callback. The CIL emitter
decides whether the operands are independent, then the runtime decides whether
their observed cost warrants a worker.

## Run

From the repository root with the .NET 10 SDK, build once and run each variant
in a fresh process. Use an otherwise idle machine for timing.

```sh
dotnet build -c Release Benchmarks/Cpu
cpu=Benchmarks/Cpu/bin/Release/net10.0/Cpu.dll
for v in direct fused parallel serial auto; do
  dotnet "$cpu" --variant "$v" --rounds 8000000 --repeat 9 --workers 2
done
dotnet "$cpu" --variant auto --trace
dotnet "$cpu" --variant auto --workers 1 --trace
dotnet "$cpu" --variant fused --workers 1 --trace
dotnet "$cpu" --variant auto --rounds 0 --trace
dotnet "$cpu" --variant add --trace
python3 Benchmarks/Cpu/check.py
```

The check script builds the project and verifies unsigned answers, admission,
time intervals, traced slots, one-worker behavior and invalid arguments.
It has no speedup threshold. Heavy checks require a working .NET thread pool
and assume a worker can reach a rendezvous within three seconds.

| Variant | What runs |
| --- | --- |
| `auto` (default) | Call generated `Preview.Cpu.Pair` directly. The host supplies only the kernel and execution budget. |
| `serial` | Call generated `SerialPair`, which orders its operands. |
| `direct` | Invoke the same callback twice in sequence in C#. |
| `fused` | Interleave both lanes in one C# loop on the calling thread. No callbacks or task scheduling. |
| `parallel` | Queue the right callback with C# `Task.Run`, compute the left in the caller and join. With one worker use the sequential path. |
| `add` | Call generated `Sum` with the two unmodified seeds. This arithmetic control ignores rounds. |

Defaults are 8,000,000 rounds per lane, nine samples, two workers and no
recording. Accepted ranges are 0 through 2,147,483,647 rounds, 1 through
10,000 samples, and 1 through 256 workers including the caller. Two lanes
cannot exploit more than two workers. The budget does not limit unrelated
threads in the .NET process.

## Reproduce the arithmetic

[Workload.cs](Workload.cs) implements the classic xorshift32 recurrence using
unsigned 32-bit lanes. Each iteration XORs the current lane with successive
shifts of itself, left 13, logical right 17 and left 5. Discard high bits at
each left shift. The seeds are 123456789 and 987654321. After 8,000,000
iterations their values are 2190678960 and 728102442. Each callback returns
the lane bits as an int. The unchecked sum modulo 2³² is reported as unsigned
**2918781402**. With ten rounds the sum wraps to 328722290. Zero rounds and
the addition control both yield 1111111110.

The fused control alternates the two left shifts by 13, the two logical right
shifts by 17 and the two left shifts by 5 in every iteration. This gives one
core independent instructions to issue while a previous result is in flight.
It also shares loop bookkeeping. Compare its wall **and** CPU time against
both parallel variants. A faster result than sequential callbacks alone
does not establish that a second core beats this single-threaded rewrite.
This control needs knowledge of the callback bodies, which the CIL emitter
cannot assume. The host does not pin a physical core.

The emitted library handles dependency evaluation and addition. C# performs
the inner loop in every variant. This experiment isolates scheduling and
interop on a deterministic compute workload. It does not measure native
MonadSharp loop throughput, I/O scalability or cross-program performance.

## Read the JSON

The executable writes one compact `monadsharp.cpu-a.v1` object per invocation.
It checks the first result and compares all later results against it. The
first call and three warmups precede the baseline pass. Keep tiny and heavy
runs in separate processes so one profile cannot train the other.

* `samples` contains one untraced invocation per entry. `wallMs` uses
  Stopwatch. `cpuMs` uses process user plus system time from Environment.CpuUsage.
  The top-level medians are independent. Compute CPU divided by wall time as a
  rough measure of cores consumed on long workloads.
* `allocatedBytes` is the process-wide managed allocation delta from precise
  GC counters. `gc0`, `gc1` and `gc2` count collections by generation.
  `threadCount` and `poolThreadCount` are process and pool counts sampled
  immediately afterwards. These counters include unrelated runtime activity.
  Clock resolution and instrumentation dominate very short calls.
* `probe` is an additional untraced invocation. Each seed's kernel interval
  identifies its managed thread and monotonic start and end nanoseconds
  relative to this invocation. `overlapNs` measures their intersection,
  `peak` counts simultaneous intervals and `distinctThreads` counts threads
  that ran a kernel. Probe CPU and wall times include the wrapper.
  The fused loop has one joint interval with a null seed for the whole
  invocation, so it reports peak one and zero interval overlap. The addition
  control has no kernel intervals.
* `probe.gatePassed` comes from **another** call for auto and parallel with
  at least two workers and at least 8,000,000 rounds. Both callbacks must
  arrive before either can continue. A timeout yields false. Null means the
  check was inapplicable. This gate proves simultaneous admission. Use the
  passive intervals, CPU ratio and sequential controls together to evaluate
  genuine CPU overlap. No gate enters any reported timing.
* With `--trace`, a separate recording warmup and second measured pass populate
  `trace.samples` and `trace.events`. One trace spans that pass. Each
  auto sample emits four events, a start and end for each of slots 4 and 5,
  with a policy reason, managed thread and relative nanoseconds. Events from
  the two operands may interleave. Other variants emit no pair events.
  `trace.wallDeltaMs` subtracts baseline median wall time from traced median
  wall time. It includes run-order noise and can be negative. Trace setup
  and snapshot copying occur outside the samples. Without the flag,
  `trace` is null.
