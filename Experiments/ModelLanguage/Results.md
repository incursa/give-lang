# What the experiment showed

**A developer can author a checked program without Give, inspect it, edit one dependency and run it with the existing verifier and executor.** In a 100-entry package the change made exactly 50 header reads necessary while all 100 approved publications completed. On this machine the compact document took about 0.46 ms to load and verify, compared with 0.64 ms for text and 5.33 ms for current JSON. The narrower profile, specialized parser and existing JSON implementation all affect that comparison.

## Correctness

[Reproduction](README.md) starts from tracked files. The original coordinator fixtures were independently copied into scratch at revision `9b27b96` and rerun. Both generated JSON packages and all 24 observations matched their original SHA-256 hashes. The old Wasm slots wrapped signed maximum plus five to −2147483644 while the checked entry failed with overflow. The [legacy control](legacy.cjs) deliberately feeds only a stripped structural plan to PlanWasm. An independently packaged checked helper retains overflow behavior. No checked document is sent through the wrapping target.

The durable [results](evidence/checks.json) include these checks.

* Both directions preserve the normalized package and canonical bytes. Python and Give agree exactly in both fee variants after matching the namespace and explicit denied-arm guard. The original seed is preserved separately. An independent Python encoding agrees with the 35-byte helper.
* 29,909 scenario comparisons each ran with all checks enabled and with call-specific proven omissions. Counts include repeated paths through the different representations. Tests cover extreme inputs, failed approval, failed or dormant headers, failed publication, mismatched acknowledgements, UTC interval boundaries, parallel requests to the shared definitions, negative guards, shared versus repeated calls, cancellation and independent completion after a fault. The independent quote oracle adds in wider precision and explicitly checks bounds. The interval oracle uses platform tick limits and direct arithmetic.
* 61 targeted rejections include unsupported versions, operations, widths, signatures, references, guard escapes, omitted completion roots, forged order and join evidence, duplicate definitions, excessive lengths, private access, forged authority and wrong binding or argument types. The callback counter stayed at zero. Every proper prefix of three compact fixtures was rejected (747 prefixes). Of 5,976 single-bit changes, 5,562 were invalid. All 414 valid mutations round-tripped back to the modified bytes through text. Validation cannot authenticate an intentionally changed valid program.
* The direct graph permits two independent group predecessors in either order. Both must settle before the join. A failure prevents the callback and a skipped predecessor remains neutral. This checks the permitted partial order without asserting exploration of every schedule.

## Size, loading and allocation

Each cell under time or allocation is **encode / verified load** for one operation. Sizes and allocation are bytes. Times are microseconds. Gzip uses the same .NET GZipStream SmallestSize setting for all nine documents.

| Workload | Format | Raw | Gzip | Time µs | Allocated B |
| --- | --- | ---: | ---: | ---: | ---: |
| Helper | JSON | 841 | 284 | 21.17 / 33.21 | 11,065 / 18,096 |
| | Text | 146 | 138 | 0.81 / 3.79 | 2,400 / 9,768 |
| | Compact | 35 | 55 | 0.40 / 2.91 | 808 / 7,824 |
| Calendar | JSON | 11,533 | 924 | 300.97 / 446.73 | 146,203 / 188,935 |
| | Text | 2,125 | 646 | 14.53 / 41.38 | 34,712 / 110,653 |
| | Compact | 483 | 322 | 3.93 / 25.76 | 2,640 / 74,908 |
| Shared | JSON | 134,899 | 1,759 | 3,527.61 / 5,325.85 | 1,707,676 / 2,510,216 |
| | Text | 31,039 | 748 | 158.24 / 639.83 | 367,344 / 1,514,205 |
| | Compact | 10,229 | 450 | 59.93 / 458.09 | 63,208 / 1,090,342 |

Rebuilding and verifying the same model directly from decoded activities measured 2.64 µs and 6,672 B for the helper, 22.52 µs and 59,259 B for Calendar, and 408.46 µs and 908,598 B for Shared. This separate clock covers Plan.Create, EntryPackage construction and profile checks. Every actual loader validates while decoding. Parsing and verification overlap, so subtracting those measurements would not isolate parsing.

The clocks exclude file I/O, compression, linking, proof generation and execution. Raw data includes exact artifact hashes, iteration counts, per-batch ticks, allocation, edit impact and semantic checks in [run 1](evidence/measure1.json), [run 2](evidence/measure2.json) and [run 3](evidence/measure3.json). The table takes the median of three process medians. Each process warms and calibrates individual operations, then records nine batches per operation with tiering disabled. Allocation uses GC.GetAllocatedBytesForCurrentThread. Host was macOS 27.2.1 Arm64, SDK 10.0.302, .NET 10.0.10 Release, same computation and execution sources as `9b27b96`. These are local warm measurements, with no startup, tail-latency, whole-application or cross-machine claim.

## Edit locality

Each edit changes one byte of each raw representation and one body. The controls use equal-width replacements. Inserting slots can renumber later local references. Compression can move unrelated bytes. These measurements give no general bound on edit distance.

| Workload | Change | Observed consequence |
| --- | --- | --- |
| Helper, 1 definition, 4 slots | Add takes the second parameter instead of the fee constant | Required arguments grow from [0] to [0, 1]. For 100 and 9 the price changes from 105 to 109. The unrestricted helper retains its overflow check in both versions. |
| Calendar, 5 definitions, 64 slots | [Half-open UTC Period rules](examples/Periods.gv) receive integer ports. Reduce the maximum valid day by one. | Both exported clients depend on the validator. A previously permitted upper endpoint now fails its contract. Each version proves 12 of 15 check occurrences across both entries. This does not transport nominal record layouts. |
| Shared, 102 definitions, 708 slots | One of two helpers switches to the header. Each has 25 fixed and 25 dynamic callers. | Proven additions drop from 50 of 100 to 25. Possible and observed header reads rise from 0 to 50 for approved requests. The total changes from 10,500 to 10,700. All 100 writes publish. |

A fresh decode allocates fresh plans. The edit control explicitly reuses the prior Plan object only when PlanDocument.Write is identical for that named body. Passing that snapshot into EntryPackage reanalyzes exactly the 50 affected entries and reuses the other 50 summaries. This measures model invalidation. It does not demonstrate a persistent cache or a source rebinding count.

## Decision

Keep the checked profile and lossless listing as an experiment. A payload limit or repeated verified loads can justify a compact reader. Text alone already shrinks the shared compressed JSON by 1,011 bytes, and compact framing saves a further 298. The legacy JSON path also performs intermediate JSON serialization, so storage syntax alone cannot explain its time. The next useful comparison is a direct JSON reader on these same workloads, with identical validation. Much of the compact load cost already lies in rebuilding the graph.

Before selecting a permanent representation, extend the semantic profile to cover linked scalar ports, nominal identities, pins, folds and explicit handoffs. Validate it with a second independent reader and real deployments. Preserve arithmetic context during extraction and require an explicit decision on version negotiation, compatibility, trust and resource limits. Nothing here authorizes a migration.
