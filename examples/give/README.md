# Give scalar programs and libraries

Run from the checkout root with .NET 10 and a POSIX shell. The programs and libraries here use sibling v3 manifests. See [operation contracts](../../Experiments/LanguageChecks/Dispatch.md) for a complete program that chooses between a default and an override. [Hundred.gv](Hundred.gv) is a complete program.

```sh
./give analyze examples/give/Hundred.gv
./give run examples/give/Hundred.gv -
./give trace examples/give/Hundred.gv - > /tmp/hundred-trace.json
```

The program returns `"500"`. The analysis reports one addition in `PlusFive` with successful results from 5 to 500. The replay contains 100 observations of that slot. Each has the zero-based iteration, source line, UTF-16 column, value and proof flag. A replay saves at most 4,096 events. A truncated prefix can omit the result or the fault. Use the separate failure field to distinguish complete execution from an escaping fault.

## Bounded state

`Fold(count, seed, step)` passes the previous state and an index starting at zero. `FoldBytes(bytes, seed, step)` passes the previous state and the next unsigned octet as an int. The source must have 0 through 65,536 items. The count is checked before the seed. A zero count returns the seed. The result and first argument of the named step have the same type, either int, long, text, bytes or a concrete record of owned scalar fields. The second argument is int. There are at most 16 separate step graphs. Each can call ordinary helpers. Nested folds, captured locals and arbitrary loops are outside this plan.

[Window.gv](Window.gv) computes consecutive Fibonacci values in a mixed-width record. The compiler checks the exact record type of the seed, first parameter and return value. The plan stores an ordered layout of field types. The seed and each new state must settle all fields in declaration order. Each right-hand side sees the same old state. A failure publishes no partial update. Ordinary record projections outside this boundary remain lazy.

```sh
echo 10 | ./give run examples/give/Window.gv -
echo 47 | ./give run examples/give/Window.gv -
```

The first call returns `"89"`. The second returns `"-1"` because the example chooses to negate the error code when the previous value no longer fits in an int.

## Result values

`Require(test, value)` checks the nonzero int before demanding the value. `Recover(attempt, fallback)` demands the fallback only on a value failure. Both alternatives must have compatible types. Invalid inputs to the runner, malformed plans and earlier serial obligations are outside the recovery expression. [Contracts](../../Experiments/LanguageChecks/Contracts.md) use the same checks. The .NET host can use `ScalarRunner.TryRun<T>` to distinguish success, overflow, division by zero, bounds, contract failure and invalid data. In Give, `Attempt(expr)` produces an `IntResult`, `LongResult`, `TextResult`, `BytesResult` or `LinesResult` according to its operand. Helpers can pass and return these records. Construction is reserved for the language. Accessing multiple fields shares the same producer and cached outcome.

| Field | Success | Failure |
| --- | --- | --- |
| `ok` | 1 | 0 |
| `error` | 0 | 1 overflow, 2 zero divisor, 3 bounds, 4 contract, 5 invalid data |
| `value` | Computed value | Zero or the empty value of the same type |

Check `ok` before interpreting the payload. An invalid byte index gives invalid data, matching the existing ByteAt contract. Invalid slice bounds, shift counts, rotation counts, code points and fold counts give bounds errors. An unused pure attempt stays dormant. Earlier serial failures, malformed programs and invalid invocation arguments remain outside the attempt. [ParseAmount.gv](ParseAmount.gv) returns an IntResult directly. A published result contains a boolean `ok`, its integer error code and a nullable payload. Numbers in the payload use decimal strings. Failure publishes null instead of the internal default payload.

[Portion.gv](Portion.gv) uses `Optional` to evaluate a payload only when its integer condition is nonzero. Options use the corresponding IntOption, LongOption, TextOption, BytesOption or LinesOption type. A published option carries a boolean `hasValue` and a nullable payload. Unlike an absent option, a present payload can fail. `Resolve` requires both named handlers. The success handler takes one payload. The other takes no arguments for absence or an int code for failure. Both must return the same type. Only the selected handler runs. The outer process accepts these outcomes and built-in owned values. Arbitrary records remain internal.

## Binary operations

The order from tightest to loosest is multiplication, division and remainder, then addition and subtraction, then shifts, then `&`, then `^`, then `|`. The predicate comparison `<` follows. Ordinary binary operators in each group associate left to right. Bitwise operands widen to the wider signed type. Shifts keep the left width, discard shifted-out bits, and require an int count in 0 through 31 or 0 through 63. Invalid counts fail even in wrapping stages. `>>` extends the sign and `>>>` fills with zeros. The resulting bit pattern retains its signed type.

RotateLeft and RotateRight use the same count limits as shifts. ReplaceByte takes owned bytes, a zero-based index and an octet value, returning a changed copy. CodePoint constructs text from a Unicode scalar value. CodePointAt indexes scalars from zero and CodePointCount counts them. For example, a supplementary emoji is one scalar and two UTF-16 code units. Length retains its UTF-16 behavior. These operations do not group combining sequences.

The [scalar interpreter](../../Experiments/MapExecution/ScalarRunner.cs) uses bounded stack spans for numeric memo entries and readiness flags. Managed values and cached failures use GC storage. Boxing and temporary allocations remain possible. Give source specifies lifetime and ownership via values, views and retention. It makes no address, allocation site or stack size promises.

## Proofs and targets

[ScalarProof](../../Experiments/Computation/ScalarProof.cs) derives intervals from the validated graph. It uses wider endpoint arithmetic, including all four products for multiplication, and narrows directly compared operands only within their signed guards. It combines alternative results conservatively. Small known folds propagate state intervals through at most 1,024 iterations within a total analysis budget of 65,536 step slots. For larger or dynamic counts, the [loop analysis](../../Experiments/Computation/ScalarProof.md) bounds linear updates across every prefix up to 65,536 iterations. Unsupported updates receive conservative ranges. A check is removable only if every analyzed use of that graph slot is safe. Unknowns keep their checks. Output intervals describe possible successful values and do not promise the computation succeeds.

The proof flag applies to addition, subtraction, multiplication, narrowing and requirements in the .NET scalar runner. Operands, guards and required predecessors still execute. Runtime checks remain for other operations. `RunChecked` retains every check. Serialized plans have no authority to supply proofs. [Regression cases](../../Experiments/LanguageChecks/ProofChecks.cs) compare the two paths and include overflow before cancellation by subtraction, shared steps, guarded arms and late failures. Scalar graphs have an [independent JS implementation](../../Experiments/PipelineJS/Scalar.md) which derives its own proofs and has a fully checked mode. Scalar v3 carries record state, result observations, rotations, byte replacement and code point operations. Earlier operations keep v1 for single graphs and v2 for named fold steps. Scalar v4 adds optional payloads and publication of result and option values. Browser text and line operations use the shared text host. The streaming backends have a separate int stage contract supporting these binary operators in .NET, CIL, JS and Wasm.

## Ordinary source libraries

[Uuid.gv](Uuid.gv) implements V4 and V7 layout, creation from supplied entropy and time, parsing, formatting and timestamp extraction. The predicates establish byte layout. Entropy, the clock and uniqueness are caller concerns. [Decimal.gv](Decimal.gv) implements checked addition and subtraction across scales, multiplication, division, comparison, parsing, formatting and rescaling for a signed long coefficient with scale 0 through 18. Reducing scale rounds once, with ties to even. See [the complete examples and conformance tests](../../Experiments/DecimalChecks/). Larger coefficients and arbitrary precision are outside this example.

Pack a library and link a consumer using a digest of the exact bytes. Pin a reviewed digest independently when sharing the artifact. A digest computed beside a new file only checks that the same bytes reach the linker.

```sh
set -eu
d=$(mktemp -d)
link_example() {
    ./give pack "$1" "examples/give/$1.gv" > "$d/$1.json"
    pin=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(sys.stdin.buffer.read()).hexdigest())' < "$d/$1.json")
    ./give link "$d/$1.json" "$pin" "examples/give/$2.gv" > "$d/$2.json"
}
link_example Uuid Normalize
printf '00112233-4455-4677-8899-AABBCCDDEEFF' | ./give run-plan "$d/Normalize.json" -
link_example Decimal RoundCents
echo -135 | ./give run-plan "$d/RoundCents.json" -
```

Expect lower-case canonical text and `"-14"`. The [source module contract](../../Experiments/LanguageChecks/Modules.md) preserves nominal declarations through binding. The executable plan projects them to fields. A linked program has one public source library and a separate consumer. Run these through the CLI. Editor auto mode expects a standalone project.
