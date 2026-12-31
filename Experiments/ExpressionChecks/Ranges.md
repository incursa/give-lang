# What does a range promise?

Run [Unwrap](../../examples/learn/Unwrap.gv) on `[café 📦]`. The two outer brackets each occupy one ASCII byte. The program borrows the bytes between them, checks the brackets, copies the payload and decodes it. The result is `café 📦`.

```sh
printf '%s' '[café 📦]' | ./give run examples/learn/Unwrap.gv -
./give test examples/learn/Unwrap.gv
printf x | ./give inspect examples/learn/Unwrap.gv -
```

Change `data[1..^1]` to `data[1..^0]`. The final bracket is now part of the output. Undo the edit. With input `x` the bracket check fails with Contract. The invalid range stays dormant. An empty input fails earlier with Bounds on the first byte. In the editor, try `data[1..^true]` to locate the type error. Removing `Retain` shows why a borrowed view cannot be passed as owned bytes.

## Endpoints

A distance is an `int` expression. A leading `^` measures it from the current view's end. Elsewhere `^` is the usual bitwise operation. Each written receiver and each endpoint has one producer, even when the expansion uses its value several times. A range borrows a view. A single position gives an integer from 0 through 255.

| On the four bytes ABCD | Result |
|---|---|
| `xs[1..^1]` | BC |
| `xs[1..^1][^1]` | The integer 67 for C |
| `xs[^0..]` | An empty view at the end |
| `xs[^4..4]` or `xs[..]` | ABCD |
| `xs[3..1]` | Bounds |
| `xs[^0]` | Bounds because the end is exclusive |

The [lowering](../../Compiler/DataCompiler.Index.cs) uses the same validated operations as a direct model. `Slice` takes an offset and length. Resolve and check both endpoints before calculating that length. An out-of-range distance becomes an invalid offset. This keeps all generated subtractions in range, even at the signed limits. `xs[^(-2147483648)..]` fails with Bounds. An overflow in an author's own `i + 1` still fails with Overflow. A single position reads byte zero of a one-byte slice. This gives Bounds (3) consistently while preserving the InvalidValue (5) behavior of a direct invalid `ByteAt`.

## Reading characters

For a `string` or `text`, `s[i]` returns a `char` at zero-based Unicode scalar position `i`. With `s = "a🎸b"`, `s[1]` and `s[^2]` both give `🎸`. `CodePointCount(s)` is 3, while `Length(s)` still counts 4 UTF-16 units. Combining marks occupy their own scalar positions. Use `(int)s[i]` for the integer code point or `Utf8(s)[i]` for byte access. An indexed write is invalid. A single negative position, `^0` or a missing element gives `Bounds`.

A text range returns an immutable string. In the same example, `s[1..2]` and `s[1..^1]` both yield `"🎸"`. The upper endpoint is exclusive and `^0` is legal here. Omitted ends mean zero and the scalar count. `s[3..]` is empty. A reversed range or a position outside `0..CodePointCount(s)` gives `Bounds` on demand. Strings retain their original code points, including combining marks. No normalization or grapheme segmentation occurs.

[Text.Search](../../examples/text/Search.gv) implements `IndexOf(input, needle)` in Give. It returns the first exact scalar position or −1 and applies no case folding or normalization. Include the file in a package and `import Text.Search;`. This version works best for short alphabets. Each access can scan the prefix, so searching a long string can take quadratic time. A linear scan would need a scalar cursor or a dedicated library operation.

## Choose the smallest contract

The [capability table](../../Compiler/GiveCollections.cs) covers existing Give values. Traversal alone supplies no exact count, replay or position. Both the deployment and the selected representation matter. A scalar `lines` input is a validated snapshot. Streaming that source through `Decode` has a separate one-pass contract.

| Client need | Available contract | Deliberate boundary |
|---|---|---|
| Sum selected values in order | One traversal of a pipeline of `ints` or `longs` | `Take` limits a prefix. No implicit count or replay. |
| Keep path segments | Materialized `lines` provides `Count` and replay | A count alone supplies no position. Generic ordered lists remain open. |
| Parse part of a file | Both `bytes` and `view` support byte positions, count and relative slicing | Use `Retain(view)` for a separate owned copy. `ReplaceByte` creates an updated copy of owned bytes. |
| Read one framed chunk | `slices` describes a cursor over frames | `Slice` on a stream of frames selects within each frame. It supplies no index into the stream. |
| Find a rate by key | [Rates.gv](Rates.gv) uses a structural shape and an explicit `IntOption` result | A missing key, a present zero and a damaged table give three distinct observations. |

Run `./give test Experiments/ExpressionChecks/Rates.gv`. In the [saved requests](Rates.gv.tests.json) code 1 is absent even with an empty amounts table. Change that key to 2 and its presence bit demands the missing byte, producing Bounds. The rate table is a library example. General dictionary syntax, custom indexers, and mutation remain design questions. See [client evidence](../LanguageBreadth/ExpressionDesign.md#which-collection-should-a-parameter-ask-for).

## Ownership and compatibility

`view` is local to a retained invocation. An intermediate can be selected, read, sliced again or copied to owned bytes. The [entry checker](../Computation/EntryRegistry.cs) validates dormant bodies too. No view may be a retained formal, result, host value or record leaf. The scalar compiler can inline a private view helper within one invocation. A public scalar boundary still requires owned values. The [runtime borrow](../Runtime/BorrowedBytes.cs) shares a lifetime across subslices, with [escape and owner reuse checks](../BorrowChecks/Program.cs).

A scalar program using byte slices keeps its existing schema. A view local to a linked scalar alone also preserves the earlier entry schema. An entry body containing a local view selects `give.entries.v6` and [`checked.views.1`](../ModelLanguage/Format.md#local-byte-views). Byte brackets require at least a `give.bundle.v4` reader. A single text index requires `give.bundle.v13` or `give.module.v5` even in an uncalled definition. An older model reader rejects the new tag before execution.

The retained scalar range operation takes a text value and two `int` endpoints. It selects `monad.computation.v7`, `give.scalar.v18`, `give.entries.v16` or `give.composition.v12` in the corresponding model. [GML](../ModelLanguage/Format.md) uses `checked.ranges.1` and `scalar.range`. Source with the new syntax needs `give.module.v21` or `give.bundle.v27` even when the range is dormant. [Parity checks](../PipelineJS/text-ranges.cjs) cover both .NET schedulers and both JavaScript proof modes.

## Reproduce the checks

[ByteWindow.gv](ByteWindow.gv) is the pre-syntax implementation with explicit checks. [BracketWindow.gv](BracketWindow.gv) accepts the same request, using four combinations of endpoint directions. Both execute the [same inputs](ByteWindow.gv.tests.json). For the first request, ABCD is Base64 `QUJDRA==`, and BC is `QkM=`. Set the second distance to 0 with `fromEnd` true and expect BCD, encoded as `QkNE`.

```sh
./give test Experiments/ExpressionChecks/ByteWindow.gv
dotnet run -c Release --project Experiments/ExpressionChecks
python3 -B Experiments/ExpressionChecks/indexing.py
```

[.NET](RangeChecks.cs) uses `System.Index` and `System.Range`. [JavaScript](ranges.cjs) computes the expected offsets separately. Both check 660 valid ranges and 2,496 bounds failures per mode, for lengths 0 through 8. [Retained checks](IndexChecks.cs) cover the same 3,156 ranges, 162 element positions, 216 substitutions, pins, failures, ordered roots, snapshots and attempted escapes. The [CLI check](indexing.py) builds plans from source and checks the independently authored 50-byte model, including a descriptor with no linked library.
