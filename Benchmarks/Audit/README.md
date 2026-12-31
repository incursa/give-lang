# Audit cross-variant benchmark evidence

Run from the repository root with Python 3.10+, a C11 compiler named `cc`, and track 21's `Benchmarks/Harness/run.py` on macOS or Linux. Everything runs locally, one compiler or child process at a time.

```sh
mkdir -p tmp
python3 -B Benchmarks/Audit/check.py --run > tmp/audit-evidence.json
python3 -B Benchmarks/Audit/check.py > tmp/audit-recheck.json
cmp tmp/audit-evidence.json tmp/audit-recheck.json
```

The first command with `--run` builds and runs generated controls, then attacks the reports. Supply `--harness PATH` to use a separate harness copy. Without `--run` the checker independently reads the saved plans and reports without executing a benchmark. A successful replay produces identical evidence. Expect 38 rejected negative controls and 15 arithmetic checkpoints. A missing file, failed comparison or accepted negative control fails the check. The raw reports, plans and local binaries stay under `tmp/audit/`.

To compare one pair or challenge a claimed ratio, use the standalone reader. It runs no commands from reports.

```sh
python3 -B Benchmarks/Audit/audit.py tmp/audit/plan.json tmp/audit/separate.json tmp/audit/interleaved.json
python3 -B Benchmarks/Audit/audit.py tmp/audit/application/plan.json tmp/audit/application/buffered.json tmp/audit/application/stream.json
```

Append `--claim 2.0` to challenge a proposed twofold improvement. Exit 1 and a JSON rejection indicate incompatible evidence or an unsupported claim. Exit 0 indicates an exploratory observation. Check the warnings and `speedup_established`, which stays false.

## What is measured

| Lane | Generated control | Checked work and output |
| --- | --- | --- |
| A matched kernel | `kernel.c` compiled twice with `cc -O2`. Separate loops and interleaved loops run in one thread. | Each runtime seed advances for 1, 2, 32, 1024, 65536 or 8000000 rounds. Check both final states, wrapping sum, update count and zero scheduler tasks and skips. |
| B whole application | `archive.py` verifies an entire generated gzip file using buffered or streaming reads. | Both program invocations include Python startup, opening, decompression, counting, SHA-256 and JSON output. Check the original 2097152 decoded bytes and digest. |

These are original, synthetic host controls. The inputs come from the assigned two seeds and a repeated byte pattern. Neither lane executes MonadSharp source, forks a scheduler task or measures a MonadSharp speedup. No external datasets, upstream benchmark applications or vendored code are included. The scripts use the installed Python standard library including gzip, hashlib and the local compression runtime. Compiler and Python versions are recorded by the harness.

A's program receives both seeds and rounds in argv. The input manifest records those values. Two independent linear chains can expose instruction-level parallelism within one worker. A different median here cannot be credited to additional threads. The independent oracle applies the linear transform over GF(2) for each run length. The second pass also executes all 16000000 updates in Python, comparing 15 checkpoints including the two-round addition overflow. No shortcut runs in either timed C variant.

## Applying the checker to another pair

Review and pin the plan **before** timing. Use the generated `plan.json` files as examples. The plan is a trusted comparison contract, separate from the two reports.

- Match the workload, lane, input identity and content hashes, work unit, expected total, worker budget, repetition counts, harness hash and expected JSON fields. Select `xorshift32-pair` for the fixed seeds or `checked-json` for an independently established application or kernel oracle. The latter needs distinct work and result keys. A single success flag, trimmed stdout or a digest without measured work does not satisfy this profile.
- Pin each variant's exact command, source identity, executable and artifact hashes and metadata. Declare `fresh-process` as the boundary and record a shared workload identifier. Distinguish `generated`, `adapted` and `upstream` separately for data and code. For either non-generated origin supply the corresponding `data_origin_ref` or `code_origin_ref` with URL, revision and license under the lowercase keys `url`, `revision`, `license`. A generated dataset remains generated when processed by upstream code.
- Use the harness options `--input-file`, `--artifact`, `--meta`, `--workers`, `--units`, `--unit` and `--expect-json`. For deterministic stdout, pin the exact bytes by SHA-256. For metrics provide `--metrics-key` and per-variant `counter_pins` for the invariants that matter, including work and skips where available. Schedule-dependent counters need their own workload-specific review.
- Both reports must match the environment, timeout and fresh-process protocol. Check every warmup and measured sample, including time units, CPU accounting and throughput. Recompute summaries from measured launches only. The local minimum is one excluded warmup and five measurements. The controls use two and seven. Process warmups do not preserve JIT or thread-pool state across launches.

The observed ratio divides the reference median wall time by the candidate median. A proposed improvement must exceed one, agree within 0.5% relative rounding, and pass two conservative screens. Reject it when sample standard deviation divided by mean exceeds 10% on either side or when observed ranges intersect. These heuristics are not confidence intervals. Startup, cache state, fixed run order, contention and frequency changes can dominate. Replicate with randomized order and isolated resources before making a performance claim.

## Second-pass review

The initial implementation missed a changed argv tail and contradictory work counters. The checker now verifies both against predeclared values. Adversarial tests reseal altered reports so a digest alone cannot pass the tests. They cover substituted artifacts and inputs, synthetic relabeling, track mixing, wrong output on both sides, truncated application work, warmup leakage, variance and inverted or inflated ratios. Artificial timing vectors are confined to negative controls.

The plan must come from a trusted reviewer. An unkeyed digest detects drift, and cannot authenticate who ran a command. The reader cannot prove an untrusted binary executed every operation, infer an algorithm from a checksum, establish physical worker utilization from environment variables or detect coordinated fabrication of both reports and the plan. Review real source, configuration, workload-specific counters and independently retained artifacts before relying on a comparison.
