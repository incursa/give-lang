# Finite loops in an independently authored model

Try [Tally.gasm](examples/Tally.gasm). The entry logs zero, adds and logs each byte up to the first 255, then logs the total. For bytes `2, 3, 255, 9` the log must be `0, 2, 3, 5`. The byte 9 has no visit. With a one-visit host quota, the log is `0, 2` and the invocation stops at the quota.

From a checkout with .NET 10, create three fresh artifacts.

```sh
mkdir -p tmp
out=$(mktemp -d "$PWD/tmp/tally.XXXXXXXX")
./give model loops Experiments/ModelLanguage/examples/Tally.gasm "$out/Tally.gmb"
./give model loops "$out/Tally.gmb" "$out/Tally.json"
./give model loops "$out/Tally.json" "$out/Tally.gasm"
cmp Experiments/ModelLanguage/examples/Tally.gasm "$out/Tally.gasm"
dotnet run -c Release --project Experiments/ModelLanguage/Checks -- \
  check-loops "$out/Tally.gasm" "$out/verified"
```

The [execution check](Checks/LoopChecks.cs) supplies the only authorized host binding, runs both schedulers and checks the log on early exit and exhaustion. Change `ordered journal` on just the loop to `pure`. The model must fail validation before execution. Removing the completion root or changing the previous write also fails.

## Calling a step

The rules here describe the count and byte operations. The later [characters profile](Format.md#character-iteration-and-text-equality) adds a string source and a `char` item. It keeps the same stop, capture, quota and completion rules.

```text
%4: i32 = iterate.bytes Tally.Advance ordered journal(%1, %2) previous %3
```

- The first input is the byte source. For `iterate.count` it is a signed 32-bit exclusive bound. Evaluate this once, then demand the seed. A nonpositive count or empty input returns that seed. The cursor knows the length without asking for any element.
- A step receives the state, the zero-based index or unsigned byte as an `i32`, and any remaining arguments as references to the caller's slots. Every visit gets fresh local cells. Uses of one captured producer share its cached value or failure across visits. Unused captures remain dormant.
- Only the final slot of a private step may build `iteration.result(stop, next)`. The stop bit is a Boolean. The state has the same type as the seed and the result of the loop. A descriptor such as `"iteration.int"` is private to this boundary. A normal call, host parameter or exported signature cannot carry it.
- Settle the step result and every completion root before admitting another item. A true stop publishes the returned state immediately after successful completion. A `continue` guard selects the prior state and a false stop bit. A `break` guard selects the prior state and a true stop bit. Earlier acknowledged writes stay observable on faults, cancellation or quota exhaustion. There is no implicit rollback.
- A read inside a step requires a `read` loop unless there is also an ordered claim. The prototype accepts a single ungrouped ordered resource. The parent loop has a claim on that same resource, including across zero iterations. All host uses must still link, even in guarded code. The [registry](../Computation/EntryRegistry.cs) derives the obligation again from the step. Grouped writes, nested loop bodies and public result-pair ports are outside this profile.

A counted loop can stop on its first visit even if its exclusive bound is 2,147,483,647. A [host](../MapExecution/IterationCursor.cs) may pass a cancellation token and `new IterationOptions(maxIterations: 100)` to execution. Quotas renew per top-level invocation and are shared across its loops and linked scalar parts. Charge immediately before each admitted item. A quota failure is a host stop outside the five recoverable scalar failures. The JavaScript reader takes `maxIterations`, `signal` and an optional `observeIteration` callback in its options. JavaScript execution is synchronous and polls the signal between visits.

## Start at a signed index

[WindowStart.gasm](examples/WindowStart.gasm) takes the first index, seed and exclusive end. Add each index to the seed and stop after a negative one. With inputs `2,9,5`, the result is `9 + 2 + 3 + 4 = 18`. With `-1,9,5` it stops at 8.

```sh
mkdir -p tmp
out=$(mktemp -d "$PWD/tmp/window.XXXXXXXX")
./give model starts Experiments/ModelLanguage/examples/WindowStart.gasm "$out/window.gmb"
./give model starts "$out/window.gmb" "$out/window.json"
printf '%s\n' '{"id":"a","entry":"Window.Sum","args":["2","9","5"]}' | ./give serve "$out/window.json"
```

The `starts` profile uses `give.model.0 checked.starts.1`, compact byte 19 and opcode 105. The call `iterate.range` carries `(start, seed, end, captures...)` to keep the state in its usual position. Its private step accepts `(state, index, end, captures...)`. The third parameter is always an `i32` and remains in the signature even if unused. The caller demands start, end and seed in that order. Other captures stay lazy. A stop commits the next state. Empty and reversed intervals have no visits.

The interval may contain 4,294,967,295 indices. A [host observer](../MapExecution/IterationCursor.cs) reads `ExactVisits` and `ExactCount` as 64-bit values. The original 32-bit properties return −1 for a value that doesn't fit. A text cursor still has unknown count (−1). Trace indices are zero-based visit ordinals. A quota of six admits a visit with ordinal 5 and refuses a seventh visit before its body runs.

Use this profile only for a retained definition or linked scalar part containing an explicit start. Such a package uses `give.entries.v20` and a linked part with the operation uses `give.scalar.v20` inside `give.composition.v14`. This codec still rejects foreign field owners. Existing zero-based programs keep their original profiles. [Conversion tests](starts.py) check all three representations, malformed arities, stale profiles, overflow and quota exhaustion.

## Representation and compatibility

See [the language reference](../DeveloperPreview/Language.md#finite-loops) for source rules. Use [the blocks profile](Blocks.md) for nested steps or multiple local values. An uncalled source helper can require `give.bundle.v5` even when the emitted plan has no loop. Only the following envelopes that actually carry iteration need newer readers.

| Model | Version | Changed contents |
|---|---|---|
| Checked scalar | `give.scalar.v11` | Loop call and private step in the existing graph list |
| Composition | `give.composition.v5` | At least one part with iteration |
| Retained package | `give.entries.v7` | A local step or call, or a linked composition with iteration |
| Readable model | `give.model.0 checked.loops.1` | Step descriptor and explicit call claim |
| Compact model | GML 7 | Three appended opcodes and the same descriptor table as the linked profile |

GML 7 uses [the existing framing](Format.md) with header bytes `47 4d 4c 00 07`. Opcodes 80 and 81 are `iterate.count` and `iterate.bytes`. Write the result type, target name, one effect byte (`0` pure, `1` read, `2` ordered), the ordered resource name if present, then ordinary references and obligations. Opcode 82 is `iteration.result` with a private descriptor and two input references. The caller stores no inferred range or skip-check flag. Existing profiles keep their exact opcode sets. Older readers reject the new tags.

The [direct byte author](../ExpressionChecks/loops.py) constructs the complete 110-byte Savings model without calling the compiler. Both directions through the listing recover those bytes and the same normalized package as [Savings.gv](../../examples/learn/Savings.gv). [Tally](examples/Tally.gasm) uses 664 bytes in text, 221 compact and 2,705 in normalized JSON. These are sizes of the examples with this experimental encoding.

## Limits and controls

- Ordinary loops use the representable bound or materialized byte length. Proof effort places no ceiling on visits. The body retains dynamic checks. In particular the add on visit 65,537 can overflow even if all earlier additions fit. Proofs for `Fold` and `FoldBytes` continue to rely on their existing 65,536-step contract.
- The scalar document has 64 graph slots including `main`. It allows at most 16 legacy fold steps among the 63 private slots. A retained package keeps the [ordinary graph and reader budgets](../LanguageBreadth/Limits.md). These are separate from the length of a run.
- The first implementation uses in-memory bytes and views. It establishes the last **logical** visit. A host can already have buffered the entire input. Unknown-length streams need a separate protocol for acquisition, cancellation and disposal.
- Run `dotnet run -c Release --project Experiments/ExpressionChecks`, `python3 -B Experiments/ExpressionChecks/loops.py` and `sh Experiments/ModelLanguage/check.sh`. They cover checked and proof-guided execution, independent authoring, malformed models, short circuiting, quotas, source pins and retained effects.
