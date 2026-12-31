# Held provider allocation on .NET 10.0.16 arm64 JIT

The candidate JIT's extra managed bytes on two held paths match a second live async state machine box plus a larger outer box. The [original diagnostic output](full.txt) comes from an independent inspection of the exact 4386eb4c candidate JIT files used in [Slot 04](../Slot04.md). No instrumentation was present during those service runs.

| Held provider | Direct C# continuation | Give inner Invoke | Give outer Run | Give sum | Extra bytes per request |
| --- | ---: | ---: | ---: | ---: | ---: |
| Quote lookup | 136 | 168 | 184 | 352 | 216 |
| Directory resolve | 136 | 168 | 176 | 344 | 208 |

The diagnostic holds the chosen provider and follows the live task's private continuation field to the returned task. Direct C# has a single continuation. Give has the provider boundary followed by the generated sequence owner. To estimate shallow managed size, the diagnostic warms and allocates an uninitialized object of each observed type and reads the current-thread managed byte delta. It then releases the provider and checks completion. These sizes describe the observed runtime layout, including object headers. They exclude any graph retained through references.

The accounting is consistent with the exact difference of paired process totals across all 12 blocks for each candidate JIT case. It does not prove all other allocations were identical, isolate execution time, or authorize removing provider isolation. No sizes are inferred for AOT, other runtimes, the baseline or independent Balance calls. The live continuation field, nested type names and allocation sizes are implementation details.

## Offline verification

~~~sh
python3 -B Benchmarks/ServiceLatency/Layout/verify.py
~~~

This checks the original C# source, raw output and Slot 04 archive hashes. It recomputes the managed byte differences from the 16 batches in each paired process, excluding startup and the individual latency traversal. An optional path to the candidate latency/jit folder also verifies every pinned JIT artifact.

## Independently reproduce the layout

On Apple Silicon macOS, use the **exact** candidate self-contained JIT output, the .NET 10.0.302 SDK and a fresh scratch path outside that output. The retained driver refuses changed files and needs neither a package feed nor a project restore.

~~~sh
sh Benchmarks/ServiceLatency/Layout/check.sh "$AFTER/latency/jit" "$NEW_SCRATCH"
~~~

The wrapper makes a private copy, renames the benchmark assembly in that copy to Reference.dll, compiles the preserved Layout.cs.txt as Layout.cs with the pinned SDK compiler and the JIT output's runtime references, then runs it using the copied apphost. It compares the complete text with the original report. The C# source and original output are unmodified. The wrapper replaces the diagnostic's original machine-specific paths with arguments and SDK discovery. Run this separately from all timings.
