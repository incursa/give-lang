# Native caller controls on Apple M4 Pro

The [separate follow-up](Bridge/Protocol.md) retained all 84 preflight checks and 112 fresh timing launches. Each entry below divides Give Native AOT time by the indicated control, taking the median of two repeat ratios. Both implementations consume the same queries. The original campaign is unchanged.

| Family | Case | C, contiguous | C, same AOT host and pinned array | C# AOT |
| --- | --- | ---: | ---: | ---: |
| route | valid | 4.44 | 3.15 | 2.83 |
| route | mixed | 4.76 | 3.39 | 2.90 |
| alpha | valid | 4.32 | 2.76 | 1.79 |
| alpha | mixed | 4.10 | 2.91 | 2.04 |
| orient | valid | 4.22 | 2.25 | 1.73 |
| orient | mixed | 4.79 | 2.55 | 1.98 |
| civil | valid | 4.28 | 3.36 | 2.52 |
| civil | mixed | 4.49 | 3.21 | 2.44 |

Route C measured about 0.99 ns/query in all three C caller configurations. The same C with a pinned array from the managed host took about 1.40 ns/query. For valid route, Give took 3.47 and 5.34 ns/query against 1.40 and 1.40 in that control (2.48× and 3.83×). Mixed route was 3.19× and 3.59×. Both cases triggered the repeat shift flag on ratios involving Give. Within-launch spread alone misses this variation. Caller and layout differences leave a substantial residual gap even in the faster repeat.

The ARM64 entry bodies inspected with `explain.py` suggest a next experiment. Route contains 117 instructions and 23 branches in Give, 46 and 8 in C# AOT and 17 and 0 in C. The C entry combines guards and uses conditional selection. Give materializes intermediate checks, ready flags and branches. Orientation includes two divide instructions in Give, zero in each reference. Civil includes six versus zero in both controls. These are static counts. Dynamic path cost, calling convention and code placement remain confounded. Keep overflow and range proofs as correctness gates on any proposed change.

From the repository root run `python3 -B Benchmarks/Matched/replay_bridge.py` to verify both the gzip and canonical evidence digests and emit every repeat, range, ratio and flag. This needs only Python and the checked-in files.
