# Give Developer Preview 1 · portable contract and workload plan

This is the pre-implementation scope. A row is a test obligation. Results belong in the release evidence. Preserve existing versioned formats and graph, input, depth and iteration limits. Diagnose unsupported target features before application execution.

## Deployment contract

| Feature | Checked .NET and proof-guided .NET | Independent JS | Direct CIL JIT and Native AOT | Standalone Wasm in Node |
| --- | --- | --- | --- | --- |
| Period intersection over UTC ticks, named nested domain records, member calls, validated construction, checked signed integers, Boolean comparisons, lazy choice | Yes | Yes | Yes | Yes |
| Numeric input and result, checked addition, subtraction and narrowing, explicit contract and overflow failures, dormant faults, shared values, completion dependencies | Yes | Yes | Yes | Yes |
| [Declared integer widths, bits and scalar characters](../NumericHost/#givenumericv2), checked casts and indexed bit reads and updates | Yes | Yes | Yes | Yes |
| [Counted loops](../NumericHost/#counted-loops) with a single numeric or Boolean state per step, including nested steps, `break` and `continue` | Yes | Yes | Yes | Yes |
| [Approved frozen readers](../../examples/tables/README.md#compile-a-numeric-reader) with numeric arguments and result, typed faults, guards and one-state root byte iteration | Yes | Yes | Yes | Yes |
| Follow-up obligation · [Immutable column edits](../NumericHost/README.md#immutable-column-edits) over a bounded numeric, Boolean, bit or character column with a scalar return | Yes | Yes | Eligible edit chains | Eligible edit chains |
| General byte iteration, multiple carried locals and per-invocation visit quotas | Yes | Yes | Outside numeric deployment contract | Outside numeric deployment contract |
| Portable scalar extensions including bytes, text, folds, typed recovery and record publication | Yes | Yes | Outside numeric deployment contract | Outside numeric deployment contract |
| [Retained folds](../Computation/ApplicationBoundaries.md#retained-folds-in-giveentriesv18) with a named pure step | Yes | Scalar plans only | Outside numeric deployment contract | Outside numeric deployment contract |
| Verified entry package, reusable calls, conditional provider reads, ordered resource claims and shared arbitration | Yes | Independent plan subset with ordered hooks | Host extension | Host extension |
| [Pinned reads and a caller-supplied response table](../LibraryDesk/README.md) | Retained local host, one integer lookup operation | No table host | No table host | No table host |
| Streaming record pipelines and global prefix demand | Yes | Pipeline subset | Existing pipeline emitter | Existing stage subset |

A module can contain domain types and private helpers. Type checking and member resolution precede lowering. The portable numeric executable consumes owned numeric fields and returns a scalar or a classified failure. Hosts own framing, data conversion, I/O, clocks, admission, cancellation and publication. No host performs the domain calculation. Compare an independently authored model with compiled source including faults. Retain separate definitions for the 100-entry application. Check a skipped provider, a failed permission and a shared ordered write. Exercise a second independent workload outside the ports.

## Performance protocol

Baseline is `8c23050fee40cbcdc9744336b7badf5eb8dc5639`. Use Release, the same local Apple arm64 machine, SDK, deployed runtime, input, completed work, worker allocation and measurement boundary for both versions. Record tool versions, raw observations, exclusions, medians and dispersion. Time one driver at a time. Use at least nine post-warm-up samples per ordinary comparison. Use at least 100 observations for p95 and 1,000 for p99. Verify answers and demand before interpreting timing. Repeat and investigate same-deployment time or memory increases over 10%. Never count absent targets as wins.

| Workload | Measured work and checks |
| --- | --- |
| [ScoreCapture](../../Benchmarks/ScoreCapture/) | Existing Queens search, PARSEC encoder, gray frames and full and early Take(10) records. Retain process and region clocks, cut policy, checksums and independent controls. |
| Numeric domain | Period queries with a matched host reference, checked plan, emitted JIT, Native AOT and Wasm. Separate sustained calculation from process launch, I/O and peak resident memory. |
| Stream and early stop | Record totals and prefix with work counters. Distinguish logical demand from physical input read-ahead. |
| Concurrent service | Fixed batch of independent requests with controlled shared publication, checked responses, cancellations and unused provider counts. Report throughput, work and resource limits. |
| Compiler and editor | Domain graph sizes and checks, 100 roots sharing bodies, edit a private helper, inspect invalidation and response time. Keep scale and cold versus warm measurements explicit. |

Use the [North Star](../../NORTH_STAR.md) thresholds and evidence rules. Report new paths as first baselines. Label comparisons whose parsers, hosts, clocks or work differ. No portfolio claims from one kernel or a small project.
