# Checked scalar plans in JavaScript

Load `scalar.js` as a browser script or require it once in Node. It installs
`globalThis.GiveScalar`. This interpreter runs independently of the pipeline
CLI, Wasm and the .NET runner.

The codecs and line transformations use the same [text operations](../Text/browser.js)
as the Data and Text targets. CommonJS loads this sibling automatically when
a plan declares one of those operations. Browser clients can include both scripts
from the checkout. Use the same realm for the scripts and browser APIs.

```html
<script src="../Text/browser.js"></script>
<script src="scalar.js"></script>
```

The text host uses standard TextEncoder, TextDecoder, `atob` and `btoa`.
Missing capabilities fail when the reader validates the plan, including
dormant slots. Integer and byte-only programs retain single-script support.

For a saved plan whose main function takes one integer, run from the repo root

```js
require("./Experiments/PipelineJS/scalar.js");
const bytes = require("node:fs").readFileSync("plan.json");
const run = GiveScalar.read(bytes);
console.log(run(42n).toString());
```

Pass the original UTF-8 document as a `Uint8Array`. The returned synchronous
function is reusable. A parameterless graph takes `run()`. A parameterized
graph takes one typed JS value. Caller input is validated even when unused.
Arrays are snapshotted before execution. Scalars use the same representation
as inputs and results.

| Give type | JavaScript representation |
| --- | --- |
| `bool` | A JavaScript Boolean primitive |
| `sbyte`, `short`, `int`, `long` | Signed `bigint` in the declared range |
| `byte`, `ushort`, `uint`, `ulong` | Unsigned `bigint` in the declared range |
| `bit` | `0n` or `1n` |
| `char` | A string containing exactly one Unicode scalar |
| `bytes` | `Uint8Array` |
| `text` | Well-formed UTF-16 string |
| `lines` | Array of strings |
| Owned record | `{type, fields}` with a string label and keyed scalar values |

Use decimal strings for integer values when writing JSON. The synchronous
API works on values in memory. A caller supplying `lines` provides the array
directly, including any empty entries. The file runner also performs UTF-8
input decoding and splitting, which are separate from plan evaluation.

## Accepted plans

A body uses `monad.computation.v1` for the original operations, v3 with text
constants, v4 with byte constants, v5 with frozen lines, v6 with column
operations, v7 with text ranges or v8 with array length operations.
A `give.scalar.v1` plan
exports just `main`. A `give.scalar.v2` plan exports `main` followed by 1–16
distinct step functions, each referenced by at least one fold. The following
features select newer schemas, with the highest required version taking precedence.

* `give.scalar.v3` includes product state, `FailureCode`, `ValueOrDefault`,
  either rotate operation, `ReplaceByte`, `CodePoint`, `CodePointAt` or `CodePointCount`.
* `give.scalar.v4` includes `OptionalValue`, `PublishResult` or `PublishOption`.
* `give.scalar.v5` includes `PublishRecord`, `PublishRecordResult`,
  `RecordError` or `RecoverRecord`. See [record publication](../LanguageChecks/RecordPublication.md).
* `give.scalar.v6` adds an owned record input.
* `give.scalar.v8` adds [nested owned record ports](../RecordInputChecks/). Child names, field labels and exact types survive transport and flat slots follow depth-first leaf order.
* `give.scalar.v7` carries Boolean slots or Boolean record fields. Numeric inputs never coerce to Booleans. `Truth` converts an integer test and `Flag` converts back to an integer guard. The compiler represents short-circuit operations with guarded slots and `Select`.
* `give.scalar.v9` uses a [typed string constant](../ModelLanguage/Text.md)
  in `main` or a step. A `Text` activity has type `text`, form `constant`,
  no inputs, integer field `literal: null` and a string property `text`.
  Other operations omit that property. Empty text still selects v9.
  Validate the Unicode and charge each occurrence, including dormant ones.
  Limit decoded UTF-8 to 1 MiB per graph and 8 MiB across definitions.

* `give.scalar.v10` requires `FormatLong` in the main graph or a fold step.
  This pure operation takes one `long` and returns invariant signed decimal
  text. A JavaScript BigInt preserves every bit. A literal anywhere in the
  program selects `monad.computation.v3`, otherwise the body stays v1.

* `give.scalar.v11` adds [finite iteration](../ModelLanguage/Loops.md) with a private
  stop flag and one carried scalar. A wide record still selects `give.scalar.wide.v1`.
* `give.scalar.v12` adds [nested steps and independent local fields](../ModelLanguage/Blocks.md).
  Its tag also covers a plan with wide records. All named steps must be reachable
  from the graph, have matching private signatures and form an acyclic dependency
  graph. A disposable invocation stack resolves only the selected values. For a
  quota use `GiveScalar.read(bytes, {maxIterations: 200, signal})` with an abort
  signal. Nested loops share that invocation's allowance. A new call starts fresh.

* `give.scalar.v13` adds [primitive values](../ModelLanguage/Format.md#primitive-values).
  The reader checks typed constants before execution. Integer operations
  and positions use `bigint` through the full 64-bit unsigned range.
  Character comparisons use code points. This version retains checked
  evaluation under both settings of `proof`. See the [bit and character checks](../ExpressionChecks/primitives.cjs).

* `give.scalar.v14` adds [text comparison and iteration](../ModelLanguage/Format.md#character-iteration-and-text-equality).
  `Same` and `Different` compare valid strings exactly. `IterateText` yields
  one scalar string per visit. The observer's `count` is −1 for text, while
  `visits` counts actual items. Admission and cancellation precede each
  fetch. The cursor closes on a break, fault, quota failure or abort.
  Both evaluator paths retain dynamic checks.

* `give.scalar.v15` carries [byte constants](../ModelLanguage/Format.md#immutable-byte-constants).
  Read canonical padded Base64 once during admission, including in unused
  branches. A caller can modify a returned `Uint8Array` without altering a
  future result. Constant payloads share the text budget.

* `give.scalar.v16` supports [frozen lines](../ModelLanguage/Format.md#frozen-lines).
  Each list carries an ordered sequence of length-prefixed UTF-8 items.
  The reader requires strict framing and valid Unicode even in dormant
  branches. It preserves a leading U+FEFF. Every published list is detached,
  including those inside a record, result or option. Run the [line checks](lines-check.cjs)
  to exercise both interpreters and mutations after publication.

* `give.scalar.v17` adds [inline scalar columns](Columns.md).
* `give.scalar.v18` adds `CodePointRange` with `monad.computation.v7`.
  Text ranges take precedence over columns.
* `give.scalar.v19` adds [independent array lengths](Columns.md#record-array-lengths)
  with `monad.computation.v8`. A retained `CountAppend` or `CountReplace` in
  the main graph or a step, even in a dormant branch, selects this pair
  ahead of text ranges and columns. Both proof settings check lengths
  and ranges on demand.

Versions 3–10 allow zero through 16 step functions after `main`. The iteration
profiles admit 63 private steps, of which at most 16 can be legacy fold steps.
The schema must match exactly. Each graph has 1–256 pure slots and one
unguarded result root. The reader validates every
slot, including dormant ones, before returning the function.

Use UTF-8 without a BOM, up to 1 MiB for v1–v8 or 16 MiB for v9 through v19 and wide records. All fields must be explicit.
Unknown fields, duplicate keys, fractional or exponent notation and numbers
outside signed 32-bit range fail during reading. Views and product state
remain internal. Options, typed outcomes and owned records have explicit publication operations.

## Owned record inputs

The v6 and later reader accepts the same JS shape that `PublishRecord` returns.
For a main parameter labeled `record.Decimal.coefficient.long.scale.int`,
the following input supplies `Field.0` as a `long` and `Field.1` as an `int`.
The descriptor sets the order, so the keys can be supplied in either order.

```js
const amount = {type: "Decimal", fields: {scale: 2n, coefficient: 12345n}};
const result = GiveScalar.read(bytes)(amount);
```

The type and field names must match exactly, including case. Supply only
the declared own keys. For nested records use the same shape recursively. The ordinary layout
admits 64 scalar leaves and 16 levels. The wide layout allows 32 levels
and derives its width from the descriptor. Type and field names are ASCII identifiers
of 1–200 characters. Integer fields require `bigint` even when input
originates as decimal strings in JSON. No coercion is performed.

The host validates all fields and copies bytes and lines before evaluating
any slot. Scalar limits apply to each field. A malformed caller input fails
even for a constant body and cannot be recovered in the graph. Entry
requirements are expressed by the compiled graph. The label alone makes
no claim about the values satisfying a source declaration.

The sole record argument is slot 1, parameter index 0. A projection uses a
zero-based decimal field index and must declare the matching scalar type.
Records cannot serve as fold step arguments or be returned directly from
the parameter slot. Use an explicit publication to return a record.
Views, options and result wrappers are invalid inputs. Nested records require v8, v9 or v10.

## Values and demand

* `Const` holds a signed 32-bit `int`. `Const64(high, low)` constructs
  a signed 64-bit `long` from two signed `int` words using the low word's
  unsigned bit pattern. `Widen` and `Narrow` explicitly change widths.
  `Copy` preserves the type.
* `Add`, `Sub`, `Mul`, `Div`, `Mod` and `Less` require equal-width operands.
  `Less` and `Nonzero(long)` produce `int` zero or one. Every demanded
  arithmetic result must fit its slot, including intermediate values.
  Division truncates toward zero. Minimum divided by minus one overflows,
  while its remainder is zero.
* `BitAnd`, `BitOr` and `BitXor` use equal widths. `Shl`, `Shr` and
  `Ushr` require an `int` count from zero through width minus one.
  Left shift drops high bits. Right shift extends the sign for `Shr` and
  fills with zeros for `Ushr`. The result retains the left operand's
  signed type even for a logical shift by zero. `RotateLeft` and
  `RotateRight` wrap the shifted bits into the opposite end of the word,
  with the same count restriction.
* Byte inputs are copied once at the boundary. `Byte` checks 0–255.
  `ConcatBytes` and inputs are limited to 1 MiB each. A `Slice` uses
  offsets relative to its parent. `ReplaceByte(bytes, index, octet)`
  evaluates all arguments, checks the index then the octet, and returns
  a copy. The original bytes remain unchanged. `ByteAt` and `ByteCount` accept both
  bytes and views. `Retain` copies a view into bytes. Views cannot escape.
* Each invocation has fresh memoized slots. Signed guards test `int`
  predicates in order, positive for nonzero and negative for zero. A
  mismatch skips the slot before its `after` predecessors. Otherwise those
  predecessors run in listed order before operands. A skipped predecessor
  satisfies this ordering. `Select` evaluates just the selected arm.
* `Require(predicate, value)` demands the value only when its integer
  predicate is nonzero. Zero raises a contract failure.
  `Recover(attempt, fallback)` demands its same-typed fallback only after
  a language fault in the attempt. This covers overflow, division by
  zero, failed contracts and bounds violations. The operation's own
  predecessors run before recovery begins. Plan errors, invalid caller
  inputs, host errors and fallback failures propagate. Unhandled language
  faults throw a `RangeError` with the failing slot.

## Text and lines

* A value holds at most 1,048,576 UTF-16 code units or bytes. A lines array
  has at most 65,536 entries and the same aggregate UTF-16 unit limit.
  `JoinLines` counts its inserted LF separators against the output limit.
  `Utf8` checks the byte limit separately from the source text limit.
* `Length` counts UTF-16 code units. `CodePointCount` and zero-based
  `CodePointAt` count Unicode scalar values. A supplementary character
  occupies two units and one scalar. Combining marks remain separate.
  `CodePoint` accepts values through U+10FFFF except surrogate code points.
  Invalid scalar values or indices raise a range fault. No normalization,
  case folding or grapheme segmentation is applied.
* Give text syntax `s[lo..hi]` selects Unicode scalars from `lo` inclusive
  to `hi` exclusive. In `"A🎸é"`, the range `[1..2]` selects the guitar
  and `[2..3]` selects just the letter e. The pure operation
  `CodePointRange(text, int, int) → text` requires
  `0 <= lo <= hi <= CodePointCount(s)`. Equal endpoints at the end are
  valid. Violations raise `Bounds` (3). This operation needs only `scalar.js`.
  Within a run, the [cursor example](../TypesBcl/ScalarText/Cursor.md)
  reuses scalar boundaries. A range used only for its UTF-16 length can
  settle from the two offsets. A returned range is always a string.
* `DecodeUtf8` preserves an initial BOM and rejects invalid byte sequences.
  `Hex` emits lowercase digits. `Unhex` accepts pairs of either case.
  `Unbase64` accepts exactly the canonical padded `Base64` representation.
  `ParseInt` accepts only `FormatInt` output, excluding leading zeros,
  leading plus signs, negative zero and whitespace.
* `SplitLines` recognizes CRLF, CR and LF, preserving empty fields.
  `Trim` and `TrimLines` use ECMAScript whitespace. `Distinct` preserves
  first occurrence. `Sort` uses ordinal UTF-16 order. `NonEmpty` removes
  only zero-length strings. `AppendLines`, `Reverse` and `Concat` preserve
  the original operands. `Count` returns the number of lines.

## Recoverable results

`FailureCode` and `ValueOrDefault` each demand a single scalar. Both can share
the same earlier slot. Successes and failures are memoized per invocation.
`ValueOrDefault` returns the original value on success and the neutral value
on failure. The neutral value is zero, empty text, empty bytes or an empty
lines array according to the declared type. Inputs and results cannot be views or internal products.
`FailureCode` returns an `int` using the following codes.

| Code | Meaning | Example |
| --- | --- | --- |
| 0 | Success | An integer result, including zero |
| 1 | Overflow | An octet outside 0–255 |
| 2 | Division by zero | Remainder with zero divisor |
| 3 | Bounds | Invalid shift, slice, text range or fold count |
| 4 | Contract | Failed `Require` |
| 5 | Invalid value | Invalid byte index or oversized concatenation |

A fault in the observation's own guards or ordering predecessors still
propagates. An invalid caller argument cannot be observed with either operation.

### Optional values and publication

`OptionalValue(present, value)` returns the neutral value for zero and
demands the value only for a nonzero flag. Publication has a stricter tag
contract. Only the `main` result slot can publish and no operand may
refer to that publication.

| Operation | Return shape | Value demand |
| --- | --- | --- |
| `PublishResult(code, value)` | `{ok, error, value}` | Only for code 0 |
| `PublishOption(tag, value)` | `{hasValue, value}` | Only for tag 1 |

The status flags are booleans. The error code is a JS number from 0 through
5. An option tag must be zero or one. Other codes and tags fail.
An absent or failed publication returns `null` in the value field.
Payloads otherwise use the scalar representations above.

## Bounded folds

`Fold.Step(count, seed)` checks an integer count from 0 through 65,536,
then evaluates the seed once. `FoldBytes.Step(bytes, seed)` uses the
same limit on the input length. Each iteration invokes the named step
with the current state at parameter index 0 and an `int` at index 1.
The second argument is the zero-based index for `Fold` and the current
unsigned octet for `FoldBytes`. Each call gets fresh slots. The result
type of the step must match the seed and the state argument. A zero-length
fold returns its seed. Step graphs cannot invoke folds.

A direct fold seed may be an integer, bytes or text. Versions 3–9
also allow a private, fixed product state such as `state.int.long.bytes`.
It contains 1–64 ordered scalar fields, which may include `lines`. `Pack` strictly
evaluates each field in order. `Field.0` through `Field.63` use zero-based
decimal indices with no leading zeros and must match the selected type.
`Copy` and `Select` preserve the entire layout. A step can accept and
return this state. The main function cannot expose it at either boundary.

## Independent range analysis

The default reader derives intervals from the validated graphs. It accepts
no proof data on the wire. To inspect the decisions or compare against a
reference that keeps all dynamic checks, use the same plan bytes twice.

```js
const optimized = GiveScalar.read(bytes);
const reference = GiveScalar.read(bytes, {proof: false});
console.table(optimized.checks);
```

The read-only report lists function, slot, operation and whether the
check was proved redundant. It describes static decisions. It gives no
execution counts. A step with no reachable iterations may have no entries.
The reference report is empty.

The analyzer uses exact BigInt endpoints. It propagates field ranges,
narrows operands under signed guards and combines paths conservatively.
For a legacy fold with a known count it can analyze up to 1,024 iterations, with a shared
budget of 65,536 step slot visits for unrolling. Otherwise, it bounds
simple direct accumulations using the allowed count and addend range.
These limits govern proof effort. Finite loops use the actual count, byte length or end of the string.
Unknown loop state falls back to its full declared range. A step check
may be removed only when all analyzed calls and iterations prove it safe.

The evaluator skips the overflow comparison for proven `Add`, `Sub`,
`Mul` and `Narrow` slots. A proven `Require` still demands its predicate
and value. Guards, predecessors and operand faults remain observable.
Proof precision can differ between engines without changing semantics.

Run `node Experiments/PipelineJS/scalar-check.cjs` for wire, type, limit,
demand, fault order, record ownership, proof and differential checks. The suite instruments
integer range comparisons in an isolated JS realm. Adding five to zero
100 times yields 500 in both modes and removes 100 comparisons.

For text range parity, build `Experiments/Library` and `Experiments/RequestHost`
in Release. From the repository root run
`node Experiments/PipelineJS/text-ranges.cjs NEW_DIRECTORY`. The check saves
the Give sources and plans there and compares both JavaScript modes with
checked and proof-guided .NET execution.
