# Quote with an actually suspended lookup

**Keep the shared-continuation implementation experimental.** It lowered managed bytes per suspended request and improved the held path, with substantial slowdowns when providers completed immediately. The separate tracing-plus-activation candidate merits review for completed JIT workloads. Its completed Native AOT cases showed no improvement and its held allocation remained above direct C#.

[Shared continuation](Slot09.md) · [Tracing plus activation](Slot10.md) · [Protocol](Protocol.md) · [CLR boundary](Context.md) · [Lifetime and parity logs](lifetime.json.gz)

## Each candidate against its own fresh baseline

| Candidate | Case | JIT paired change [interval] | Native AOT paired change [interval] |
| --- | --- | ---: | ---: |
| Shared continuation | Denied | +40.43% [+37.72%, +42.60%] | +8.73% [+7.67%, +9.86%] |
| Shared continuation | Completed | +70.29% [+68.48%, +73.97%] | +17.61% [+16.42%, +18.70%] |
| Shared continuation | Suspended | −4.21% [−5.73%, −2.82%] | −8.82% [−10.09%, −7.95%] |
| Tracing plus activation | Denied | −46.82% [−47.10%, −46.09%] | +0.88% [−1.11%, +1.37%] |
| Tracing plus activation | Completed | −30.12% [−31.55%, −29.29%] | +1.72% [+1.51%, +3.14%] |
| Tracing plus activation | Suspended | +1.50% [−0.61%, +2.02%] | −2.28% [−3.77%, −0.0014%] |

The baseline was the same seq build in both slots. Each run relaunched it in 12 balanced blocks. All four immediate-completion slowdowns in Slot 09 exceeded the 5% flag, in both orders. The matched and direct C# changes in those cells were each below 1.2% in magnitude. The Slot 09 held AOT result met the improvement flag. Its candidate took 0.995× matched C# time [0.975, 1.004], an interval that includes equal time. It took 1.957× direct C# time.

In Slot 10 the JIT results on immediate completion were faster than both baseline and matched C#. The candidate took 0.701× matched C# time for denied and 0.812× for approved requests. Relative to direct C# it still took 2.180× and 1.912× respectively. AOT approval slowed by 1.72%, below the 5% flag. Held JIT was unresolved. The upper endpoint of the small held AOT change is close to zero and matched C# moved −2.00%. Avoid a claim of a clear held service advantage. All estimates are exploratory per cell, including the separate control and launch-order results in the two full reports.

## Managed bytes per request for a held lookup

Every request had an incomplete lookup and incomplete export before release. Authorization and lookup were admitted, publication deferred. All arms consumed the response before the next request. Each total is the median across 12 fresh processes of process-wide managed bytes divided by 131,072 measured requests. The delta columns are within-block candidate Give minus the named comparison. All blocks had identical allocation deltas for each row. Fractions include common process activity. No subtraction or object layout assumptions were used.

| Candidate | Mode | Previous Give | Candidate Give | Direct C# | Matched C# | Δ previous | Δ direct | Δ matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Shared continuation | JIT | 520.0050 | 360.0050 | 304.0050 | 464.0050 | −160.0000 | +56 | −104 |
| Shared continuation | AOT | 520.1041 | 360.1050 | 304.1050 | 464.1050 | −159.9991 | +56 | −104 |
| Tracing plus activation | JIT | 520.0050 | 448.0050 | 304.0050 | 464.0050 | −72.0000 | +144 | −16 |
| Tracing plus activation | AOT | 520.1041 | 448.1048 | 304.1048 | 464.1048 | −71.9993 | +144 | −16 |

The shared candidate adds shared09 to the trace07 split. It changes the pending-read representation, provider activation, context capture and continuation driver. The separate control adds trace-act10 to trace07. Its provider activation source and context checks match Slot 08 byte for byte, and its emitter and generated Quoting.dll match Slot 07. The workloads use the same CLR provider contract. These experiments are separate paired comparisons to seq. Subtracting across slots would not isolate the cost of suspension, a single instruction or any interaction between changes.

## Correctness and replay

Both studies retained all 432 launches, warmup checks, 6,912 measured batches per slot and the raw CPU and timestamp observations. The baseline binaries, inputs, ordered launch keys and 348 adversarial checks and 36 full trace outcomes per slot are identical. Each candidate also passed the separate 8,192 Quote cases, IL decoding, Directory reentry, binary cancellation and fault tests. The separate activation control passed ContextBoundaryChecks. None of these are throughput claims for binary, traced or independent calls.

The optional CLR lifetime gate ran in a separate .NET 10.0.16 arm64 JIT process for each baseline and candidate. In each of four tracing and installation combinations, zero of eight provider targets remained reachable after forced collections while the completed tasks were retained, and zero after dropping them. This bounded observation does not imply a universal reclamation guarantee. The two builds in each slot also returned identical 80-line callback parity output. The retained log artifact stores the original observations and DLL identities, independently of timing.

~~~sh
python3 -B Benchmarks/ServiceVariants/check_suspension.py
~~~

The checker verifies both raw hashes, pins, work, callback controls, report bytes, baseline equality, chronological order, lifetime outputs and every held allocation subtraction. The full reports include the commands for individual replay. To prepare new inputs follow the [series instructions](README.md) with --variant shared09 or combo10, then --patch for trace07 followed by --patch for the corresponding additional overlay. The implementation owner supplies the source overlays. Use the ServiceParity controls on matching DLLs and run --lifetime in a fresh process. The test overlays in order were parity 0679f63b, serviceboundary a9391d66, foreign 391e39c3 and lifetime e64cf682. They change only the diagnostic project.
