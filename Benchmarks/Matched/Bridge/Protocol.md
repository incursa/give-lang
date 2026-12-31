# Post-capture host controls

This is a separate diagnostic triggered by the sealed first campaign. Before collecting new data, select all four families with a repeatable >2× native gap in either case. Run route first, then alpha, orient and civil, each valid and mixed. Include every original label and the untimed boundary probes. Keep the original family votes unchanged.

Use a fixed seed of 621203 plus the family index. Run both shuffled A and reversed B with three warm-up and nine observed batches of 1,024 passes over 2,048 preloaded queries in each fresh process. Keep the original one-processor settings. Use tmp/give-preview/measure.lock for timing. Report ns/query and ratios of medians in each repeat, including variability and failed work.

| Arm | Caller and transport | Computation |
|---|---|---|
| aot | Original Native AOT host, managed array and out parameter | Original generated Give |
| cs-aot | Same host and ABI | Original checked C# |
| native | Native C caller, contiguous records, four values in, status and value struct out | Original C |
| jagged | C caller, separately allocated rows, same value ABI | Same C |
| array | C caller, separately allocated rows, array pointer and count in, status and out parameter | Same C with width check |
| host-values | Original Native AOT Program.cs and jagged input, direct native call passing four values | Same C |
| host-array | Original Native AOT Program.cs and jagged input, direct native call passing pinned array pointer and length | Same C with width check |

Clang -O3, no LTO. Both bridge arms statically link the same C object with direct P/Invoke. The imported arithmetic is a bounded leaf without blocking, allocation or callbacks. Suppress its per-query GC transition. This is an ABI control. It leaves some managed/native boundary cost. Compare native to jagged for layout, jagged to array for argument transport, array to host-array for caller plus boundary, and aot to host-array or cs-aot for residual gaps. No subtraction of separately timed medians to attribute exact costs. ARM64 linked instruction counts guide inspection but are not execution counts. Exclude all controls from the primary campaign.
