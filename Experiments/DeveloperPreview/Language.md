# Give source language · Developer Preview 1

For the rationale behind a rule, see the [decision register](../../docs/decisions/README.md).
The [design notes](../../docs/design/README.md) describe changes under consideration.

This reference specifies the source and execution rules used by the [walkthrough](README.md). Use `give.project.v3` for a new program or packed source library. Wire versions identify individual representations and can differ within a project. The [implementation ledger](../LanguageChecks/Language.md) includes wider research profiles and the [North Star](../../NORTH_STAR.md) describes future work.

## From source to an entry point

Source is UTF-8. `//` comments extend to the end of the line. Names are case-sensitive. Use ASCII letters, digits and underscores and start with a letter or underscore. Use ordinary identifiers distinct from built-in operations. In Give v3 a parameter or local may use a type spelling such as `string text` or `var bytes = Utf8(text);`. The names `text`, `bytes`, `lines`, `view`, `int`, `long` and `bool` still denote types in type positions. Duplicate bindings, hiding and conflicts with operations remain errors. A qualified name is a sequence of identifiers separated by dots. File paths supply diagnostic locations. They never supply a namespace.

A standalone project has a sibling file such as `Quote.gv.json` containing `{"schema":"give.project.v3","source":"Quote.gv"}`. A complete `Quote.gv` follows.

```gv
namespace Print.Quotes;

public record Order {
    int sheets;
    requires Positive;

    operation long Cost(int cents) {
        return Widen(self.sheets) * cents;
    }
}

private bool Positive(int n) { return n > 0; }

public long main(int sheets) {
    return Order(sheets).Cost(75);
}
```

Run `./give check Quote.gv` and `printf 6 | ./give run Quote.gv -`. Expect `"450"`. Zero fails at construction. A standalone program may omit both the namespace and visibility keywords, as in [Booklet.gv](../../examples/print/Booklet.gv). A namespaced program declares `public main`.

Keep the namespace, imports and hooks in the header. Declarations can follow in any order. A record can mix fields, validators and methods. The order of fields determines positional constructor arguments. Local names become visible after their initializers. Square brackets indicate optional syntax and braces around a grammar term indicate repetition.

```text
unit        = [ "namespace" path ";" { "import" path ";" } { hook } ]
              { declaration }
declaration = [ visibility ] ( record | function | constant | staticClass )
staticClass = "static" "class" name "{" [ visibility ] function { [ visibility ] function } "}"
visibility  = "public" | "internal" | "private"
record      = "record" name "{" { field | "requires" name ";" | member | arithmetic } "}"
field       = type name ";"
member      = [ visibility ] "operation" function
arithmetic  = "public" "static" type "operator" [ "checked" ] ( "+" | "/" )
              "(" type name "," type name ")" [ requires ] [ ensures ] body
function    = type name "(" [ parameters ] ")" [ requires ] [ ensures ] body
parameters  = type name { "," type name }
requires    = "requires" "(" expression ")"
ensures     = "ensures" "(" expression ")"
constant    = "const" type name "=" expression ";"
hook        = ( "read" | "ordered" name [ "(" names ")" ] )
              type name "(" [ parameters ] ")" ";"
```

This grammar gives the common forms. Top-level visibility and hooks require a namespace. [Contract types and their operations](../LanguageChecks/Dispatch.md) and [serial regions](../LanguageChecks/Language.md) extend the common forms. Use [the parser](../../Compiler/Parser.cs) and [unit header reader](../../Compiler/GiveUnit.cs) for the full syntax accepted by this revision.

| Intended boundary | Check from the checkout root | Produce an artifact |
| --- | --- | --- |
| One pure program | `./give check app.gv` | `./give plan app.gv` |
| Closed pure library, one namespace | `./give check --pack Incursa.Time examples/periods/Instants.gv examples/periods/Periods.gv` | Replace `check --pack` with `pack` |
| Pure consumer with one pinned import | `./give check --link MODULE.json SHA256 CONSUMER.gv` | Replace `check --link` with `link` |
| Pure library importing a sealed module | `./give check --pack --module BASE.json SHA256 Give.Text Ordinal.gv Fields.gv` | Replace `check --pack` with `pack` |
| Pure consumer with a pinned dependency chain | `./give check --link --module BASE.json BASE_SHA MODULE.json MODULE_SHA CONSUMER.gv` | Replace `check --link` with `link` |
| Persistent application with several roots | `./give check --package [--entry NAMESPACE.NAME ...] [--record-entry NAMESPACE.NAME ...] [--library COMPOSITION.json] [--module MODULE.json SHA256] UNITS...` | Replace `check --package` with `package` |

All checks use [the same analysis](../../Compiler/DataCompiler.cs) for ordinary expressions, type compatibility, record members and contracts. `check` and `check --link` check types before target selection. An otherwise well-typed multi-argument `main` can fail planning with `GV3000` because the process adapter accepts zero or one input. `check --pack` validates the library interface. `check --package` also verifies retained calls, root signatures and the deployment size bound. Package sources are explicit files without a required sibling manifest. A missing binding context in a v3 project produces `GV4012`. The CLI never searches disk for an import by its spelling.

To compile source, use `./give compile --target TARGET PROGRAM.gv NEW_DIRECTORY`.
For a [saved model](../OfflineKit/README.md#compile-a-saved-model), use
`./give compile-plan --target TARGET PLAN.json NEW_DIRECTORY`. Both commands
require an [explicit target](../../docs/decisions/0001-compilation.md#command-compatibility).
Choose `cil`, `aot` or `wasm`. For a supported numeric model, `cil,wasm`
produces both images and their joint manifest.

## Multiline lists

In current Give you can leave one comma after the last item in a nonempty list if a line break occurs between its parentheses.

```text
int Total(
    int left,
    int right,
) {
    return left + right;
}

int main(int n) {
    return Total(
        n,
        3,
    );
}
```

This applies to typed function and record operation parameters, lambda parameters, calls and record construction. A line break in a comment counts. A one-line `Total(n, 3,)`, a leading comma or a missing middle argument is an error. The rule does not extend to angle brackets, hook or theorem declarations, or interface and shape signatures. The parser retains the original trivia. The comma does not add an argument or change the emitted computation.

A multiline list or simple generic array loop requires at least `give.module.v23`, or v24 with imports. The [module versions](../LanguageChecks/Modules.md#pin-an-imported-library) depend on the library’s own syntax. A wrapper can import v23 without itself using v24. In a bundle, these features need v28, a [retained record transform](../ScaleChecks/README.md#record-inputs-and-results) needs v29, and a generic loop over a field or helper result or with a computed return needs v30. A guarded accumulator update, fixed storage in a unary record, a private field in that record or an integer array in a unary generic helper signature needs [v31](../ExpressionChecks/collection_sources.py). The highest requirement wins. Earlier source profiles reject the new syntax, including in unused declarations.

## Substituting an expression

A value, an extra pair of parentheses around it and a fresh single-use local have the same type in the same scope. Keep the producer in the same branch, loop and ordering context. Naming the result of one read can deliberately share it. Repeating the read can issue another call.

`candidate is Nonzero` supplies a Boolean. The right operand names a compatible shape or an explicitly implemented interface. Use the Boolean in a condition, a call, a local initializer or a larger expression, including `(candidate is Nonzero) && enabled`. A failed test returns false. A fault in the validator still fails. The [expression checks](../LanguageBreadth/CompilerOrder.md) distinguish a test of that receiver from a test of a previous value. The same test works inside a namespace with private contracts.

## Console applications and static helpers

[Hello.gv](../../examples/learn/Hello.gv) imports `Give.Console` as its only import. This standalone v3 profile needs a namespace and a public int main. Only main can perform console effects. Each ordered call shares the stdout receiver. A completed write stays visible through a later failure. Use `public serial int main()` when an earlier conversion must succeed before an otherwise independent write.

For a [Console caller with pure libraries](../../examples/learn/ConsoleLibrary/README.md), put `--source LIBRARY.gv` or `--module FILE SHA256` before the caller on `give check`, `give test` or `give run`. Repeat for each dependency. The caller requires a v3 project and owns the `Give.Console` import. Every library must be free of host hooks, even in unused declarations. Each sealed dependency needs its pinned modules. The compiler checks the full selection before the program can read input or write output.

- Use `Console.Write(value);`, `Console.WriteLine(value);` or `Console.WriteLine();` as statements. Values may be text or interpolatable scalars. The host flushes every write and WriteLine adds LF. Use `$"Value: {x}"` or `"Value: " + x` for a labeled `int`. Either spelling uses invariant decimal formatting.
- With `main()`, `Console.Read()` returns a Unicode scalar as int or −1 at EOF. `Console.HasLine()` waits for a scalar or EOF without advancing. A blank line counts. `Console.ReadLine()` consumes the line without its terminator. At EOF with no remaining text it fails with InvalidValue. All reads share one cursor. CRLF, CR and LF become LF. ReadLine accepts up to 1 MiB of UTF-8 payload.
- Pass `-` to read stdin or specify a file. Omitting the input supplies an empty stream. Alternatively, let main take one integer, `bit`, `char`, `bool` or `string` argument for the whole input. Such a main cannot also read from the console.
- [Portable operations](../ConsolePortable/README.md) include WriteStyled and WriteLineStyled, capability queries, and grapheme count, indexing and estimated display width. The measurements are pure provider calls. A constant initializer cannot invoke them. The [contract checks](../ConsoleChecks/README.md) cover stream ownership and earlier artifacts.

Try the [prompt program](../ConsoleChecks/Prompt.gv) with two lines of input.

```sh
printf 'Ada\n23\n' | ./give run Experiments/ConsoleChecks/Prompt.gv -
```

Run `./give run examples/learn/Hello.gv` without an input. Status codes range from 0 through 125, with zero for success. Console tests specify `input`, `stdout` including newlines and exactly one of `exit` or `failure`. A fault can leave an earlier write visible. [Test cases](README.md#test-and-share-a-standalone-project) distinguish the two outcomes. Pure projects keep their existing JSON result and scalar replay. Console projects target the entry runner. `give inspect SOURCE.gv` lists static guards and stdout order. `give analyze SOURCE.gv` reports the same entry summary and proof as `give inspect-route` on its package. [Ordered output example](README.md#inspect-ordered-output).

In a v3 scalar or console project, a local `static class` groups pure functions called as `ClassName.Function(args)`. It has no instance, `self`, mutable fields or public library export. A record operation uses `self` to access the current value. See [the complete example](../../examples/learn/Classes.gv).

Double-quoted v3 strings use JSON escapes and valid Unicode scalar values. The compiler preserves the exact scalar sequence. Each retained literal, including `""`, uses one slot. Validate every source spelling before removing unused expressions. The compiler checks up to 1 MiB of decoded UTF-8 per source body and again across the literal occurrences in each emitted plan. A retained package may contain 8 MiB across definitions. Source bytes, encoded document size, scalar positions and UTF-16 length are separate counts. See [the runnable example and limits](../ModelLanguage/Text.md).

Rebuilding a project with literals can change its plan digest. Use `./give plan --legacy-text FILE.gv` for the original expansion and 85-scalar limit. The editor uses the new default. Keep old artifacts and verify downstream pins before [migrating](../ModelLanguage/Text.md#keep-or-migrate-an-existing-build).

## Raw strings and interpolation

Try [Packing.gv](../../examples/learn/Packing.gv). The function builds a JSON string for fixed labels, a count and a Boolean.

```csharp
var total = 6 * boxes;
var caption = $"Pencils: {total}, empty: {boxes == 0}";
var path = """C:\forms\new""";
var label = $$"""
    {
      "unit": "{{if (boxes == 1) { "box" } else { "boxes" }}}",
      "count": {{total}}
    }
    """;
```

- A run of at least three quotes opens a raw literal. Close it with the same number. Choose a longer run than any quotes inside. Backslashes, Unicode and line endings are literal. Use `""` for empty text.
- For multiple lines, place the opening and closing delimiters on their own lines. The line ending after the opener and the one before the closing line are framing. Match the closing line's spaces and tabs at the start of every nonblank line. Blank lines can have a shorter prefix. Give removes that margin and retains any extra whitespace and interior CR, LF or CRLF.
- With `$"..."`, normal JSON escapes apply. Double a brace to include it literally. With a raw string, zero dollar signs means all braces are text. With `d` dollar signs, `d` opening braces introduce a hole. Shorter runs stay literal. A longer run can include up to `d − 1` literal braces outside the hole. Increase the dollar count to enclose longer runs.
- Write an ordinary Give expression in each hole. Nested calls, quoted values, choices and further interpolations keep their own lexical scope and source locations. A hole accepts a string, an integer or bit in invariant decimal, a single `char` or a `bool` rendered as `true` or `false`. There is no automatic conversion for records, bytes or collections. Suffixes for alignment, locale and formatting are unsupported. Use a serializer for arbitrary JSON strings. Interpolation provides no escaping or parameter binding.
- A demanded occurrence evaluates once. Reusing a local shares its value. Separate calls are distinct. Unselected holes stay dormant. Independent inputs of a concatenation settle even on failure and the leftmost fault is reported. Ordered roots keep their own completion rules. A failed earlier expression does not turn the remaining holes into conditional code.
- The limits are 16 nested templates and 64 expression parts, including each hole, nested calls, operators and groups. Literal fragments count against the existing text and graph limits, even when unused. The [checked model](../ModelLanguage/Format.md#formatting-signed-64-bit-integers) uses one `FormatLong` activity per runtime `long` hole. It never widens the graph cap.

`GV2025` identifies a bad delimiter, `GV2026` a malformed hole and `GV2027` a mismatched margin. `GV2028` rejects these spellings in legacy mode. `GV2029` points at an unsupported value. Fix `{{Byte(pencils)}}` by supplying `{{pencils}}`. The [editor](../Editor/README.md) locates names inside the expression while treating surrounding text as data.

## Names, types and expressions

In a Give statement block, use `var x = 5;` to infer the type or `int x = 5;` to declare it. The [Numbers project](../Editor/examples/Numbers.gv) uses an explicit type between two output calls. A local needs an initializer. It sees the preceding bindings and the new name is available only after initialization. Redeclaration and hiding follow the same rules for both forms. Later updates must satisfy the declared type. A fitting constant and lossless widening work. Use `int count = (int)wide;` for a checked narrowing. Keep `var` for a local function. A counted `for` accepts `int` or `var` for its index.

Typed locals require current lowering. Their [compatibility checks](../ExpressionChecks/typed_locals.py) cover `give.module.v20` and `give.bundle.v26`. The next versions, v21 and v27 respectively, cover the [new statement, loop and text forms](../ExpressionChecks/extended_sources.py), record arguments to `Require` and [completion of serial calls](../ExpressionChecks/serial_boundaries.py). A module that imports a pinned dependency uses v22. Executable model versions follow the retained operations.

- A top-level namespaced declaration defaults to `private`. Files of the same namespace in a package share declarations and imports. Use `internal` to make a record, function or constant available to importing namespaces in the same compilation. Neither private nor internal declarations are service entries. The [checkout example](../../examples/access/README.md) shows how source access and explicit entry selection interact.
- A record operation or static function without a modifier keeps its enclosing type’s visibility. `private` limits a member to its declaring type, including a loop in another method of that type. `internal` limits access to the package. `public` cannot widen the enclosing type. Fields currently share their record’s visibility. A modifier on a field gives `GV4013`. Field-specific access still needs consistent construction, projection, immutable update and serialization rules.
- A sealed library can import other libraries by explicit pin. A pure module has no host hooks. A [retained read library](../LanguageChecks/Modules.md#libraries-with-read-declarations) can declare named reads with owned scalar ports. The application supplies the actual bindings. Use `import Incursa.Time;` and call `FromTicks(a,b)` by its short name. Only public declarations and public members of a pinned module are visible to its clients. There are no import aliases. Ambiguous imports, cyclic imports, duplicate declarations and private types in public interfaces fail binding. File renames and argument permutations preserve the packed bytes. Source edits, even to comments, require a new pin. [Module identities and compatibility](../LanguageChecks/Modules.md).

Pass each artifact and its SHA-256 digest with `--module`. Supply the entire dependency graph when packing, linking or packaging an importer. The artifact records only its direct dependencies, in canonical order. A caller that imports `Give.Text` need not import `Give.Characters` to use a text operation. Providing the character artifact for verification never brings its declarations into the caller’s scope. Packing and standalone linking reject missing, stale, conflicting or extra dependencies. A package may contain other libraries. Their presence grants no imported names. See [the worked text library](../TypesBcl/ScalarText/README.md) and [billing client](../IncursaCompatibility/Pinned/README.md).
- A private `shape` describes required fields and operations. A private `interface` requires an explicit claim. In the [postage library](../../examples/refinements/Postage/), a parcel satisfies `Weighed` by its fields, while each service declares `implements Rate`. A default implementation and an override share the same preconditions and postconditions. A `Self` parameter or result requires a known concrete receiver and matching override. Calling through a general view cannot recover that identity.
- In a package, keep these contracts and their implementations private to the declaring namespace. Expose plain concrete records or functions over owned types. An accessible record-owned operation wins over a contract operation of the same name. A pinned module hides its private and internal members from callers. Inside the module its own operation names keep their original meaning. A scoped module with private contracts starts at v21, or v22 with pinned dependencies. Multiline lists or generic array traversal select v23 or v24.
- A linked scalar entry may publish an imported record. A public signature in a retained package can expose only a built-in or a public type owned by its own namespace. A private helper can use imported types. A public function with record parameters or result can be called within the package. By default, host entries have built-in owned inputs and outputs. Select a [public record result](../RequestHost/#publish-a-record-from-a-retained-entry) explicitly with `--record-entry`. Inputs still need built-in owned types. See the [same Period result on both paths](../../examples/periods/Reschedule.md#why-an-imported-result-behaves-differently) and the `GV4011` diagnostic.
- Records are immutable. A constructor takes fields in order. A concrete type has nominal identity, including its defining namespace inside a retained package. Equal field layouts alone cannot convert two concrete types. Nested products are acyclic. The reader accepts up to 32 levels. The expanded descriptor and field offsets must fit the host representation. The [wider record profiles](../RecordInputChecks/README.md) distinguish representation limits from target and publication limits. Retained nested fields use records in the same namespace. Use [shapes and explicit interfaces](../LanguageChecks/Contracts.md) on the open-contract source path. Version 4 packed libraries use concrete records.
- `x.Cost(75)` supplies `x` as the first parameter, `self`. A member can observe a field or call a helper. Each demanded receiver must satisfy its validators, even if a member body returns a constant. In v3 an owned member requires the whole receiver. A direct field read or an equivalent free helper can leave other fields unused. See [the receiver examples](../../examples/receivers/) and [the proposed change](../Computation/LanguageCoverage.md#receiver-validity-and-updates). `requires Positive;` names a pure, non-serial function taking all declared field types in order and returning `bool` or `int`. False or zero means `Contract`. A fault inside a validator retains its own cause. Function `requires` gates the body. `ensures` can refer to the parameters and `result`. Contracts cannot authorize effects.
- `var name = expression;` binds one producer with inferred type. Using that name twice shares it. Two calls create distinct occurrences. A value expression such as `if (test) { x } else { y }` selects one arm. Both alternatives must type-check. The test accepts a Boolean or an integer with zero meaning false. `&&` and `||` short circuit. See [blocks and assignment](#blocks-and-assignment) for statement conditions, early exits and changes to local bindings.
- `bool` has its own type. The familiar signed `int` and `long` are 32 and 64 bits. See [integers, bits and characters](#integers-bits-and-characters) for all widths. Intermediate arithmetic and narrowing are checked. Mixed widths widen before the operation. A wider result never repairs earlier overflow. `Widen(n)` preserves the signed value. `Narrow(n)` checks the result. Integer division truncates toward zero. Minimum divided by −1 overflows, its remainder is zero, and a zero divisor faults. Shifts require a count in range. [Named constants](#required-constants) can hold closed Boolean, integer, bit, character, string, [byte](#immutable-byte-tables) or owned record values checked during binding. For example, `const string Prefix = "Order ";` can be used as `Prefix + FormatInt(n)`. See [precedence, constants and numeric rules](../LanguageChecks/Language.md#named-constants).
- Unary `+` and `-` work on any `int` or `long` expression. Both preserve the operand width. Unary plus keeps its value. Negating the minimum of either width overflows when demanded. A minus immediately before digits still forms a signed literal, so `-2147483648` is a valid `int`. In [Reversal.gv](../../examples/learn/Reversal.gv), try changing `-Widen(cents)` to `Widen(-cents)` and run `./give test examples/learn/Reversal.gv`. Only the minimum input fails because the edit negates it before widening.
- Use `string` for Unicode strings. In a type annotation, `string` means `text` unless a visible value type such as `record string` claims that name. In that scope, use `text` for Unicode strings. Parameters, functions, locals and fields named `string` remain ordinary identifiers. A library resolves types in its own declaration scope, so an import in the caller cannot change an existing signature. The model keeps the `text` label for Unicode strings. See [Welcome.gv](../../examples/learn/Welcome.gv). For two text operands, `a + b` means `Concat(a, b)`. A `char` on either side of a string contributes its single scalar. Two characters alone do not select string concatenation. `"Count: " + n` formats an `int` on the right. For the reverse order write `FormatInt(n) + " items"`. `"n=" + 1 + 2` gives `n=12` and `"n=" + (1 + 2)` gives `n=3`. Larger integer types and booleans still need an explicit formatter or interpolation. `Utf8` converts text to `bytes`. Byte offsets and slice lengths count bytes. `ByteAt` gives an unsigned byte as an integer. `Slice` borrows a bounded range. `Retain` makes an owned copy. Views cannot cross a process boundary. CLI JSON preserves integer precision with decimal strings, bytes with base64 and `lines` with arrays of text. [Record input and publication](../RecordInputChecks/) preserve the nested type and field names.

## Closed alternatives

A union names the possible forms of a value. This checkout supports
nonrecursive alternatives with owned scalars, concrete records and
[collections](../ArrayChecks/parcels/README.md).

```give
union Decision {
    Accepted(int count);
    Waiting(int minutes);
    Rejected();
}

int Seconds(Decision result) {
    return result switch {
        Accepted(count) => count * 15,
        Waiting(delay) => delay * 60,
        Rejected() => -1
    };
}

int main(int n) {
    return Seconds(if (n < 0) { Decision.Rejected() } else { Decision.Accepted(n) });
}
```

Write `Type.Case(arguments)` to construct a value. Use parentheses for an
empty payload too. A declaration may have 1 to 32 cases with up to 31
fields in total. Give checks case names, arity, payload types and visibility.
No conversion by field layout is available. The ordinary bounds on
flattened record width and depth apply. Use
[references to earlier rows](../../examples/collections/assembly/README.md)
to model a tree or a graph with shared children. A reference can have
its own record validator. Only fields in the supplied case run input
validators at a component boundary.

A `switch` follows its subject like an index or member selection. It binds
before binary operators. Use parentheses to group a compound subject.
Write one arm per alternative, in any order. The binding names belong
to that arm's expression. Every expression must type-check. Their result
types join as for `if`. There is no fallthrough or default.

Demanding the result checks the subject and selects one arm. Only the
values used in that arm are demanded, subject to the usual guards,
contracts and serial completion rules. A one-case switch still checks
the subject. Unused alternatives never run to construct default payloads.

A union can be a record field or an array element. Use a
[typed component](../ArrayChecks/alternatives/README.md) to pass a union
across the host boundary. `GV2134` covers the declaration and construction,
`GV2135` covers the selector and arms, `GV2136` lists missing cases and
`GV2137` rejects an untyped product boundary. Earlier source kits do not
include this grammar.

## Private generic collections

[Slots.gv](../../examples/generics/Slots.gv) uses one definition of indexed lookup for strings and integers. The programmer chooses how many elements to store and what to return on a miss.

```gv
namespace Tickets;

private record Slots<T> { T first; T second; }

private T At<T>(Slots<T> items, int i, T fallback) {
    return if (i == 0) { items.first } else {
        if (i == 1) { items.second } else { fallback }
    };
}

private Slots<T> With<T>(Slots<T> items, int i, T value) {
    return Slots<T>(
        if (i == 0) { value } else { items.first },
        if (i == 1) { value } else { items.second });
}
```

`With<int>(prices, 1, 42)` creates a new pair and leaves `prices` available. A lookup outside this pair selects its fallback. An out-of-range update keeps both original fields. These rules come from the two functions. Each field is lazy. Publishing a whole constant demands both fields and their validators.

For a collection with one payload type, declare one fresh type parameter on a data record. Use that parameter in at least one field as `T`, `T[]` or an application such as `Lookup<T>`. Other fields may be `int`, `int[]` or `bool`. A generic helper can accept or return integer arrays beside fields or parameters that carry the payload type. Instantiate explicitly with an owned scalar, a local concrete record, a [public record from a direct import](../LanguageChecks/Modules.md#imported-record-elements) in a retained package, or another closed product such as `Pair<Rate>`. See [the dictionary](#use-a-dictionary-in-two-programs) for the separate two-parameter rules.

Both ordinary records and generic records can hold constructed records. An ordinary field supplies concrete arguments such as `Lookup<int>`. An open field can forward the enclosing parameters in declaration order. Check the containing record and the stored value separately for access to private fields. For example, [bin cards](../CollectionContracts/BinCard.gv) use `Index<T>` to pass a batch to the library that owns it.

```csharp
private record Index<T> { Batch<T> rows; }
private record Cell<T> { Lookup<T> match; }

private Cell<T> ReadCell<T>(Index<T> index, int key, T fallback) {
    return Cell<T>(Latest<T>(index.rows, key, fallback));
}
```

The wrapper can pass `index.rows` to `Latest<T>`. Only the declaring library can read the batch’s private columns. If the stored type uses a file-private template, its enclosing records and their arrays stay in that file. A public template can instead be shared through a private record in the consuming namespace. The [stock history example](../CollectionContracts/StockHistory.gv) retains two snapshots with separate availability flags, so stored zero and a blank label remain distinct from missing values.

A library can fix the key type and let its callers choose the payload. The [platform directory](../CollectionContracts/Platforms.gv) keeps numbers and display names in separate dictionaries with the same string keys.

```csharp
private record Directory<V> { Dictionary<string, V> byCode; }

private Directory<V> Register<V>(Directory<V> catalog, string code, V item) {
    return Directory<V>(Add<string, V>(catalog.byCode, code, item));
}
```

In a one-parameter declaration, either position of a pair may be `int`, `bool` or `text`. The other position must be the enclosing parameter. Write `string` for `text` when no visible type declares that name. The helper passes both arguments explicitly to `Add`. A concrete client may write `Register(numbers, "B", 2)`. For `Dictionary<K,int>`, a lookup compares keys, so the compiler checks that the caller's `K` supports equality. For `Dictionary<string,V>`, the same lookup places no equality requirement on `V`.

Mark a generic record field `private` to let only the owning library read it. If any field is private, only the owner can construct the record. Consumers call the owner's public helpers. The compiler checks access even in dormant helpers and reports `GV2090` for a forbidden projection or construction. A template argument never grants permission to inspect its fields.

The open checker validates every declaration, even if it has no callers. It permits parameter forwarding, grouping, integer literals and comparisons, Boolean guards, choices, field selection and construction on a declared template. Forward a call using the same type variable. Access to a field of an unconstrained element, implicit operations on the element, effects, cycles and unsupported open bodies fail at the declaration. Each closed call then follows ordinary validation and demand rules.

In a helper with one type parameter, you can add and subtract two known `int` values. A [stack](../../examples/collections/Stack.gv) uses `stack.count - 1` as an index and keeps its element type generic. The open checker rejects arithmetic on an unconstrained `T`, including in unused helpers. A demanded integer overflow has the same behavior as in an ordinary function.

A private generic function can serve other files in the same namespace. When an ordinary caller supplies values with known types, it can omit the type argument. Keep a private record template and every signature involving that template in its own file. A helper can still use the record internally. The [meter application](../../examples/collections/readings/README.md) passes its private `Reading` to a helper in a second file and exports only two integer operations. A closed product cannot appear in public or internal package signatures. A scoped module can contain private generic functions behind concrete exports. Basic single-file helpers need `give.bundle.v20` or `give.module.v11`. Explicit cross-file helper calls require at least [module versions 27 and 28](../LanguageChecks/Modules.md#pin-an-imported-library). Earlier programs retain their original versions. Runtime plans contain concrete types and use existing operations.

### Statements in a generic helper

A pure helper with one type parameter can keep local state, update it,
return early and use a counted loop with `break` and `continue`. This
helper picks a position and leaves the fallback unused on a hit.

```give
T Pick<T>(T[] rows, int slot, T missing) {
    for (var i = 0; i < Count(rows); i++) {
        if (i < slot) { continue; }
        if (i > slot) { break; }
        return rows[i];
    }
    return missing;
}
```

The compiler checks both branches before any caller chooses a type.
Returning `i` would be invalid even if all current calls used `int`.
Putting `missing` in a scalar loop accumulator demands the initial value
even if the first visit replaces it. Keep a fallible fallback in the
final return to skip it on a hit. Loop indexes and parameters
are read-only. The [stack and buffer helpers](../../examples/collections/growth/README.md#drop-unused-positions)
use the same rules to copy a live prefix. The narrower rules for generic
`foreach`, array predicates and callbacks still apply.

### When type arguments can be omitted

Give can infer a helper's type arguments from the values passed to it. For example, the [transit service](../CollectionContracts/Stops.gv) starts with an empty sequence of stops. The empty factory takes no arguments, so spell out `Stop` there. The following calls get that information from the sequence and the records they receive.

```csharp
var route = Push(Push(Start<Stop>(), Stop("Park", 4)), next);
var stop = Read(route, index, Stop("closed", 0));
```

The same rule works for two type parameters on a local or directly imported helper. A private [delivery tariff](../CollectionContracts/Tariff.gv) passes its stored dictionary to `Find` and `ValueAt` without repeating either type. In [the parcel invoice](../CollectionContracts/ParcelInvoice.gv), `GetOr(rates, method, -1)` sees a dictionary of strings and integers, a string key from `foreach` and an integer fallback. Each piece of evidence must agree with its position in the declaration. An unshadowed `string` and `text` describe the same type.

- An ordinary caller can infer a private helper in the same namespace or a visible helper from a directly imported template library. [Inventory](../CollectionContracts/Reservations.gv) calls `AtOr(stock, slot, -1)` and `AtOr(names, slot, "missing")` using the [same helper in a second file](../CollectionContracts/StockSlots.gv). The first call selects `int` and the second selects `string`. Keep explicit types on generic record constructors and calls in an open generic body.
- In [Loading fees](../CollectionContracts/LoadingFees.gv), the constant `Rates` supplies the declared dictionary type to `GetOr(Rates, zone, -1)`. Inferring the type reads the declaration. The normal constant builder still checks the initializer and charges its work. For `Require(condition, item)`, the value type comes from `item`. The condition still runs first when the result is needed.
- A visible read declaration in the same namespace can supply its scalar return type. In the [museum counter](../LibraryDesk/Museum/README.md), the fallback in `FrozenGetOr(Prices, exhibit, PartnerPrice(exhibit))` has type `int`. A stored price of zero skips the partner just like a positive price. The inferred call still needs the same host binding as the explicit call. This rule does not apply to ordered operations.
- Inputs can include named values, ordinary function results, array elements, public fields and expressions with a known result type. Every required variable needs an exact type. Give does not infer from the destination or choose a conversion between widths. A call with missing or conflicting evidence gives `GV2084`. Supply the type explicitly to check the arguments against a particular signature.
- A caller can use its own concrete record as a type argument. A pure caller in an inline retained package can also use a public concrete record from a direct import in private storage and helper calls. In the [inventory lesson](../../examples/collections/inventory/README.md), `At(Cuts, n, Inches(-1))` infers `Inches` from `Page<Inches>` and its fallback. A private field can hold that same type directly. The declaring library still checks its own validator.
- In an editable caller, [append a ninth cut](../../examples/collections/inventory/grow/README.md) to a `Series<Inches>`. A private `Inches[]` works as well. Keep the entry scalar and the whole package free of host declarations. To reuse the caller, [move the lookup into a library](../../examples/collections/inventory/reuse/README.md) with scalar exports and supply its pinned dependencies. On a scalar link, pass an eligible public field such as `row.value` instead. See [scope and format limits](../GenericScopeChecks/README.md).

In the editor, hover over a verified call to see its closed signature and the label `inferred`. Go to Definition still opens the generic declaration. A change to a dependency can change that signature. Rebuild with the [source and its pinned imports](../LanguageChecks/Modules.md#pin-an-imported-library). The source format records that inference was required, even when the executable plan matches the fully annotated program.

### Traverse a generic array

A helper with one type parameter can iterate over a [stable array expression](../GenericForeachChecks/README.md#iterate-a-stable-value). For example, `samples.values`, `((samples).values)` and `Copy<T>(Items<T>(samples))` can each supply a `T[]`. Give evaluates the source once. You can name it with one immutable local alias. The source and its alias initializer must be independent of the changing accumulator. Choose `T` or `var` for the item. For example, this helper uses one assignment per visit and returns the original fallback on an empty array.

```text
public T Last<T>(T[] items, T fallback) {
    T result = fallback;
    T[] source = items;
    foreach (T item in source) {
        result = item;
    }
    return result;
}
```

After a loop that updates an accumulator, use the final value directly or in a checked expression. For example, a copy operation can collect rows in a `T[]` and return `Series<T>(copy)`. A conditional can select a fallback before reading the first item of a possibly empty copy. The other supported loop form returns from the loop body and has a fallback after the loop. The open check runs before any caller supplies `T`. It rejects mutation of the item or source, chains of aliases, nested loops and arithmetic on an unconstrained element. See the [tested examples and limits](../GenericForeachChecks/README.md).

### Select rows without losing a stored zero

[Bin labels](../CollectionContracts/LabelBatch.gv) stores integer keys beside values of type `T`. Its result carries a separate flag.

```text
public record Lookup<T> { bool found; T value; }
```

`Latest<T>` visits the rows in order and tracks the position and last match in one accumulator. An `if` inside the loop may assign the accumulator once. An optional `else` must assign the same accumulator. A skipped assignment keeps the previous state. The [batch picker](../CollectionContracts/SelectBatch.gv) uses the one-arm form to keep the first matching items. Later visits still count against the iteration budget.

In [the stock query](../CollectionContracts/BinSigns.gv), a matching quantity of zero produces `"0"`. A missing bin produces `"missing"`. Use `Valid<T>` before a lookup to distinguish unequal column lengths from an empty batch. The owner can combine Boolean flags using `!`, `&&` and `||` in a helper with a flag-bearing input or result. The right operand is evaluated only when needed.

### Import a collection

The [Page library](../../examples/collections/README.md) declares only public templates. Put its file in the package or supply an approved `give.module.v12` module. Import the namespace with `import Give.Collections;` and write `Page<int>`, `At<int>(page, i, fallback)` or `With<int>(page, i, value)`. The importer supplies the concrete layout and runs its own validators. The [shipping and measurement examples](../SharedExamples/README.md) close the same templates over different types.

Use one file with 1 to 64 public generic declarations in a template library. Keep ordinary definitions, host operations and imports out of that file. Import names apply across the consuming namespace. Two imported templates with the same name or a conflicting declaration produce `GV2086`. For scalar linking, use an owned scalar or a concrete record in the consuming namespace as the element. To keep another library’s record type as the element, use a [retained package](#what-gets-checked) with private storage. Existing call, expansion, depth, label and validation limits still apply.

For a pure `main`, `./give link` also accepts pinned public templates, including a pair with two type parameters. Use all the direct and transitive pins. Only the directly imported declarations are in scope. A concrete wrapper can close a template over its own private record and use a private helper with one or two type parameters. The caller can pass the wrapper's result to another function without gaining access to the hidden template. Ordinary record partners keep their validators. A partner with private contract dispatch or an unrelated library with its own array storage may still require `./give package`. [Link examples and refusals](../GenericForeachChecks/README.md#link-through-a-wrapper).

See [helper limits](../GenericChecks/README.md), [record layout limits](../GenericRecordChecks/README.md), [operation tests](../GenericOperationChecks/README.md) and [the ordinary Give collection scorecard](../../GENERICS_PROGRESS.md).

To inspect, run or test a pure function on a whole array or nested public
record, see [component inputs and saved cases](../ArrayChecks/Components.md#run-and-test-a-function-from-the-checkout).
Before upgrading a shared type, [check its public fields and cases](../ArrayChecks/Components.md#check-an-interface-before-upgrading-a-library).
The command checks field names, owners and nested validators.

## Grow an immutable collection

Write `int[]()` for an empty integer array. Use `Append(xs, item)` and `ReplaceAt(xs, i, item)` to produce new values. Keep the result in a local or pass it on. Other references still see their original values. If a local declaration shadows an array operation, rename it before using that operation in a generic helper. Imported templates keep their declaration-site meanings. Read with `xs[i]`, count with `Count(xs)`, or use `xs[^1]` for the final element. Use a guard or an explicit fallback when absence is expected. An out-of-range access or replacement fails with `Bounds`. A demanded failure while building a constant stops the build.

Try [the parcel desk](../../examples/collections/growth/README.md) to grow a typed buffer, take a list snapshot, and reuse a popped stack position. For indexed traversal, use `for (var i = 0; i < ListCount(items); i++)` and read `ItemAt(items, i)`. The [collection reference](Libraries.md#collections) lists the operations and their bounds behavior.

[Series](../ArrayExamples/Series.gv) defines a collection in Give. The library chooses how to handle negative indices, missing values and replacement. A zero-argument helper can start an array or a collection that holds one. A helper taking storage can return an `int` count or a `bool` test. Write one explicit element variable, forward it unchanged through the open helper calls and instantiate at each client. [Growth](../ArrayExamples/Growth.gv) uses one builder at compile time and runtime.

~~~sh
d=$(mktemp -d)
./give package Experiments/ArrayExamples/Series.gv Experiments/ArrayExamples/Growth.gv > "$d/growth.json"
./give serve "$d/growth.json" --checked <<'REQUESTS'
{"id":"saved","entry":"Growth.Stored","args":["10"]}
{"id":"local","entry":"Growth.Newest","args":["4"]}
{"id":"missing","entry":"Growth.Newest","args":["0"]}
REQUESTS
~~~

The stored element is `"30"`. The runtime builds return `"9"` and `"-1"`. The [FastId alphabet](../../examples/fastid/array/README.md), [tariffs](../ArrayExamples/Tariffs.gv) and [labels](../ArrayExamples/Legend.gv) share the same library. Each application sets its own duplicate and lookup rules.

### What gets checked

A pure client can [link a pinned library that stores arrays privately](../ArrayExamples/README.md#link-a-library-with-private-storage). The client and the library can each have their own `Row[]`. On the scalar link path, each library supplies its own record elements. It can project imported fields into a local record before storing it. A standalone client can [link a public template](../GenericForeachChecks/README.md#link-through-a-wrapper) directly or use it through an ordinary pinned wrapper.

In a retained package, [the growing inventory](../../examples/collections/inventory/grow/README.md) imports both `Collections` and `Length` and uses a private `Series<Inches>`. The original `Length.Inches` type and its checks survive storage. A `Millimetres` value with the same layout is still a type error. Keep the library pure and expose scalar operations. A separate editable caller can supply a [conditional read](../../examples/collections/inventory/bins/supply/README.md). The [module rules](../LanguageChecks/Modules.md#imported-record-elements) cover both source and pinned dependencies.

Each element is an owned scalar or a finite concrete record. Nested records retain nominal types and their constructor checks. A demanded field can leave sibling fields unevaluated until publication. Publishing a constant forces every stored field and validates the complete result. A pure retained package can pass [arrays of public records](../LanguageChecks/Modules.md#record-arrays-between-modules) directly between functions in different modules. Public records can also contain arrays of owned scalars or public records. In the [report example](../../examples/collections/batches/README.md), a caller reads `report.batch.rows[0].period.start`. A public element can carry its own variable-length collection. In the [trivia example](../../examples/collections/trivia/README.md), each token has a separate `leading` array, so `Count(result.tokens[i].leading)` can differ for each position. Entry arguments and results must use the existing public ports. Use a concrete local, an explicit element variable or a constructed record before `[]`. Jagged arrays, range slices, borrowed elements and direct writes through an alias are unsupported.

An array can hold a private record with its own variable-length fields.
In [Receiving](../../examples/collections/receiving/README.md) a private
`Load` holds tags of type `ulong[]`. Appending a new tag returns a new
list of tags. Replacing the dictionary row leaves the previous list
intact. Another module sees only the public `Shipment[]`.

The [departure board](../CollectionContracts/Departures.gv) keeps two kinds of lookup results. The fields have different types even when both arrays are empty.

```csharp
private record Board {
    Lookup<int>[] minutes;
    Lookup<string>[] notices;
}

private Board EmptyBoard() {
    return Board(Lookup<int>[](), Lookup<string>[]());
}
```

Use `board.minutes[position].found` to distinguish a zero-minute wait from an unknown wait. Indexing preserves the element’s field access rules. A template with its own array fields cannot serve as an array element. A private template in any type argument keeps that array in the declaring file, even when the record stores no value of that argument.

A helper can store the same lookup shape for different payload types. This excerpt from [LastReading](../CollectionContracts/LastReading.gv) uses the [Labels](../CollectionContracts/LabelBatch.gv) library. It works for both item counts and names.

```give
private record Log<T> { private Lookup<T>[] items; }

private T LastFound<T>(Log<T> history, T fallback) {
    var last = fallback;
    foreach (var row in history.items) {
        if (row.found) { last = row.value; }
    }
    return last;
}
```

A missing reading leaves `last` unchanged. A present zero or blank replaces the previous value. For an empty log the loop makes no visits and returns the fallback. [LockerLog](../CollectionContracts/LockerLog.gv) shows how to initialize the column with `Lookup<T>[]()`, append a reading and access it by position. The loop variable uses `var` to pick up the complete element type.

In [Readings](../../examples/learn/Readings.gv), zero samples make the average undefined. The final batch is still available. `Count(batches)`, `batches[0].samples`, `batches[^1].samples` and a `foreach` reading just `samples` all work. Moving `average` before or after `samples` makes no difference. Request the average for that zero-sized batch and the division fails.

A record array has a length independent of its data fields, even for a record with one field. Demanding the length checks the preceding edits and any constructor predicates. A replacement evaluates the index expression and the new constructor before checking the resulting index against the old length. Indexing a record to construct another array still checks the source index. An absent row can therefore report `Bounds` before a division in an unused field. An invalid row can report `Contract` before a payload fault in the same column. A wrapper must satisfy its own validator before it exposes an array. Ordered calls and explicit serial work retain their original requirements.

Demand for a field applies to its whole column, including earlier versions used to build it. A failing later row on the same field path can still prevent reading an earlier one. Selecting a nested record preserves the checks on that path and leaves unrelated paths alone. An array of scalars still needs its complete column to count elements. Returning a whole record requires all of its fields.

The compiler stores a checked column for each scalar leaf of a record. Columns are private. They cannot satisfy a shape by exposing the backing bytes. Each column includes a 44-byte header. A window and the combined literal payload in an ordinary body each have a 1 MiB limit. The [execution checks](../ColumnRunnerChecks/README.md) explain validation, fault order and accounting. A [single-use loop](../LinearColumnChecks/) can grow an integer column in private storage. Other repeated appends can copy increasing amounts of data. Budget charges stay the same. Keep builds within both the [compile budgets](#required-constants) and model limits.

Basic array syntax first appeared in bundle v21, open template module v13 and scoped concrete module v14. Array traversal and record updates that need independent lengths select source bundle v27 and concrete module v21, or v22 for a module with pinned imports. Earlier concrete modules and bundles keep their original column demand. Open templates use the consuming unit’s layout. The array syntax requires current Give with inline text, including in an unused declaration. Runtime versions depend on retained operations. [Column operations](../ColumnModelChecks/README.md) select computation v6, scalar v17, composition v11 and entry v15 for ordinary columns. The portable listing uses `checked.columns.1`. [Independent lengths](../ColumnModelChecks/README.md#record-array-lengths) require computation v8, scalar v19, composition v13 or entry v17 and `checked.lengths.1`. An integer computed entirely at build time can keep an older profile. The numeric CLR and Wasm targets support fixed-width reads from static columns. In the entry body they can also lower up to 32 appends, replacements and joins along one path for the eight fixed-width integer types, `bool`, `bit` and `char`. The element type must match exactly. The target validates even unselected cells of a demanded constrained column. Join arms must have identical initial column bytes. Their lengths may differ. A loop can read a captured version if every caller supplies a compatible origin. An update leaves earlier versions available. Guards, prerequisites, bounds and later index calculations keep their usual demand. See [the numeric checks](../NumericWasmChecks/column-updates.cjs), [dictionary deployment](../NumericWasmChecks/dictionary.cjs) and [JavaScript execution](../PipelineJS/Columns.md).

Changing a column inside the loop, exposing updated storage as raw bytes, switching element types, joining different origins or publishing a column as an output stays outside this numeric path. An unsupported route reports `GV3010`. The existing 4,096-expansion budget also counts generated read decisions. Exceeding a deployment limit reports `GV3011`.

## Use a dictionary in two programs

[Dictionary.gv](../../examples/collections/Dictionary.gv) pairs a key array with a value array. The library author chose insertion order and a linear search. Its private fields prevent clients from reading the storage or calling the record constructor. A client can walk the entries with `Size`, `KeyAt` and `ValueAt`. Use `GetOr` for a lazy fallback and `ContainsKey` when the fallback is also a valid stored value.

[The tariff calculator](../DictionaryExamples/Tariffs.gv) builds a `Dictionary<string,Rate>` of validated records. Run these commands from the repository root.

~~~sh
mkdir -p tmp
d=$(mktemp -d tmp/rates.XXXXXXXX)
./give package examples/collections/Dictionary.gv Experiments/DictionaryExamples/Tariffs.gv > "$d/rates.json"
./give serve "$d/rates.json" --checked <<'REQUESTS'
{"id":"free","entry":"Tariffs.Quote","args":["pickup"]}
{"id":"miss","entry":"Tariffs.Quote","args":["nowhere"]}
REQUESTS
~~~

The replies are `"0"` and `"-1"`. Edit the last `Add` in `Standard` to repeat the key `"pickup"`. The build rejects the duplicate. Change that call to `Replace` and the existing key keeps its position with a new value. At runtime, replacing a missing key or inserting a duplicate fails the contract when demanded. Both operations preserve the previous dictionary.

[FastId](../../examples/fastid/dictionary/README.md) uses `Dictionary<char,int>` with the same library. It imports a common alphabet for encoding and decoding. Its decoder stores two columns with no build loop left in the package. Each lookup still searches the keys in order.

Give checks two-parameter helpers at declaration time, including unused branches. If the arguments cannot be inferred, specify both types in declaration order. Helpers can use element fields, arrays, checked index and update operations, local variables, counted loops, conditionals and calls forwarding the same two parameters. `==` and `!=` on a variable require a comparable scalar or a record declaring [field equality](#record-equality) when the helper is used. This requirement follows other calls. An unsupported type argument produces `GV2089`. An external read or construction of a private representation produces `GV2090`.

A module declaring these templates uses `give.module.v15`. Bundled source declaring them uses `give.bundle.v22`, or v23 if it also carries ordinary records through a loop. Both preserve the original checked source. Executable formats depend on retained operations. The [target tests](../NumericWasmChecks/dictionary.cjs) cover static numeric lookups on CLR and Wasm. Dynamic writes and text or byte results remain outside the numeric target.

### Record equality

The owner of a concrete record with one visible scalar field can declare equality on that field.

```give
public record BinId { int number; equality(number); requires Valid; }
private bool Valid(int number) { return number > 0; }
```

Compare two `BinId` values with `==` or `!=`. A `ShelfId` and a plain `int` are different types, even if the number matches. The compiler reads the field on each operand under the normal guards and applies its scalar comparison. Constructor checks still run when needed. This works for integers, `bit`, `char`, `bool` and ordinal text. The field name must match exactly. A second field, a nested record, an array, a generic declaration or a second equality clause is invalid (`GV2131`). The word `equality` remains available as a type or field name.

In the [typed bin example](../../examples/collections/inventory/bins/typed/README.md), `Empty<BinId, Inches>()` needs only storage. `Add`, `GetOr` and `Replace` call `Find`, so they also require equality. `KeyAt` returns the original typed key. No integer conversion, ordering or hash follows from equality alone. Use [scoped modules](../LanguageChecks/Modules.md#record-equality-declarations) to share a declaration.

An ordinary helper can compare two values of the same type parameter.

```give
public bool Matches<T>(T a, T b) { return a == b; }
public bool Changed<T>(T a, T b) { return !Matches<T>(a, b); }
```

A caller can write `Changed(BinId(7), BinId(9))`. Give infers `BinId` and checks the equality requirement from `Matches`. Calling `Changed` with two unmarked records fails with `GV2089`, even in a skipped branch. At runtime, a skipped comparison leaves the operands alone. See the [search example](../GenericForeachChecks/README.md#search-by-equality) for a loop that demands the key on the first comparison.

### Lossless integer codes

The [indexed rack](../../examples/collections/inventory/bins/typed/frozen/README.md) keeps the same key and value types. Its record owner also permits an explicit conversion to `int`.

```give
public record BinId { int number; equality(number); ordinal(number); requires Valid; }
```

`(int)bin` reads the validated field and preserves its value exactly. This works on a direct expression and inside a two-parameter helper using an explicit cast. The owner must name the same sole field in both declarations. Its full type must fit in an `int`. A validator that restricts a `long` to a smaller range cannot establish this property. Invalid declarations produce `GV2132`. Both names remain ordinary identifiers outside these clauses.

There is no implicit conversion, reverse cast, comparison across record types, or user-supplied hash function. Use `BinId(n)` to construct the record. `FrozenKeyAt` returns a `BinId`. The [library](../../examples/collections/FrozenDictionary.gv) chooses how to store and probe the index. The code distinguishes keys even when two codes have the same remainder.

For a dictionary that grows at run time, use
[`EmptyIndex<BinId, int>()`](../../examples/collections/inventory/movements/README.md).
`SetIndexed(stock, bin, quantity)` inserts or updates a balance and keeps
the first insertion position. The helper that computes a bucket is private
to the template library. The [API reference](Libraries.md#growing-index)
lists the other operations.

## Choose a direct lookup at build time

[The frozen dictionary](../../examples/collections/FrozenDictionary.gv) keeps insertion order. The author chose to allocate an index for a nonempty range when its width is at most 256 and no greater than twice the key count. `Freeze` computes the range, creates a column of zeroes and writes each row number plus one. Zero in this index means absent. A stored value can be zero. A dense read checks both ends of the range before subtraction. For a sparse set of 8 through 256 keys, the library uses [deterministic hashing](../../examples/collections/README.md#sparse-integer-and-character-keys) with at most 513 slots. All other sparse inputs use ordered search. Both strategies handle keys at opposite signed extremes without subtracting them.

[FastId](../../examples/fastid/frozen/README.md) freezes a dictionary from the encoder’s alphabet. [The tariff calculator](../DictionaryExamples/FrozenTariffs.gv) uses integer keys and validated records. Run the latter from the repository root.

~~~sh
mkdir -p tmp
d=$(mktemp -d tmp/frozen-rates.XXXXXXXX)
./give package examples/collections/FrozenDictionary.gv Experiments/DictionaryExamples/FrozenTariffs.gv > "$d/rates.json"
./give serve "$d/rates.json" --checked --iteration-limit 0 <<'REQUESTS'
{"id":"zero","entry":"FrozenTariffs.CityQuote","args":["43","99"]}
{"id":"gap","entry":"FrozenTariffs.CityQuote","args":["42","99"]}
{"id":"position","entry":"FrozenTariffs.Position","args":["40"]}
REQUESTS
~~~

Expect `"0"`, `"99"` and `"1"`. Key 43 was inserted first, key 42 is missing and key 40 occupies position one. A new insertion produces another value with its previous index cleared. Call `Freeze` again to select a layout. Replacing a value preserves all positions and reuses the existing index. Both operations leave earlier snapshots intact. `RuntimeQuote` runs the same builder on request data and needs an iteration budget.

A two-parameter template may use `int` or `int[]` fields alongside its generic fields. An open `(int)` conversion requires `bit`, `char`, `sbyte`, `byte`, `short`, `ushort`, `int` or a [record declaring an ordinal](#lossless-integer-codes) on one of those field types. Give reports `GV2091` for an unsupported argument, even if a particular call passes a small constant. The requirement follows forwarding calls. It only applies to operations that need the conversion. General text keys work with the [linear dictionary](#use-a-dictionary-in-two-programs).

The [read capability examples](../CollectionContracts/README.md) separate counting and indexing from membership and a one-pass traversal. They use concrete Give functions. The proposed cursor lifetime rules are design work. No special syntax or compiler rule assigns dictionary behavior to a name.

## Specialize a package for selected entries

Pass `--specialize` before `--entry` or `--catalog` to `give package` or `give check --package`. The compiler works on the verified package after ordinary source checks and required initialization. It follows known inputs across calls and removes unused private work and storage. All selected entries share the result. The [frozen decoder](../../examples/fastid/frozen/README.md#try-a-hit-and-a-miss) demonstrates removing two loops and a column. [Check an unrelated fare application](../SpecializationChecks/README.md) with a dynamic branch and an older model profile.

Compilation without the option keeps previous output and pins. Recompute the digest of any specialized artifact before approval. The option preserves existing model formats and public signatures. The actual work charged by host limits can change. Source-level editor operations and the scalar numeric deployment path continue to use the original compiler output.

## Write a library theorem

A theorem states an equation under explicit premises. A derivation can be written by hand or inferred. For example, [this ordinary Give library](../../examples/collections/predicates/Colocated.gv) defines two generic functions and uses them in a theorem.

```csharp
public theorem OrdinalRead(int[] c, int i) proves c[i] == i {
    requires ForAll<int>(c, (int j) => c[j] == j);
    requires InBounds<int>(c, i);
    rewrite forward;
}
```

The callback takes an index into `c`. The library's traversal stops at the first false predicate. Its bounds helper checks both ends. The compiler verifies the bodies when it interprets these calls as premises. Try [calling the same functions at build time and at runtime](../../examples/collections/predicates/README.md). The typed expression callback `bool(int)` is confined to a generic array helper and cannot escape. The name of either helper can change.

`./give proofs examples/collections/predicates/Colocated.gv` prints a checked `give.theorems.v1` document with explicit steps. Here the inferred step is `by Instantiate(0, i, 1);`. This uses the first premise at index `i` and cites the second for membership. Omit `rewrite forward;` to state a lemma only. [Use another namespace](../../examples/collections/predicates/RateLaws.gv) by importing it and including the helper sources in the command. Private declarations remain private. Theorems contribute no runtime entries.

A consumer passes `--specialize --proofs FILE` to `give package`. Repeat `--proofs` for multiple source files or supply a single neutral JSON model. Malformed evidence fails the build. Application requires the premises to hold at the actual use, including its guards and callers. If the optimizer cannot establish them it retains the ordinary operation. Proof files stay outside the executable. [Reproduce a complete example](../LibraryProofChecks/README.md) including a different language producer, quotas and independent verification.

## Integers, bits and characters

Run [Signals.gv](../../examples/learn/Signals.gv) with `printf 170 | ./give run examples/learn/Signals.gv -`. The result is `"✓ 170 → 43"`. The high bit of 170 requests a reply. The program clears that bit and sets the low bit in its response. It can still print the original number.

| Width | Signed | Unsigned |
| --- | --- | --- |
| 8 | `sbyte` | `byte` |
| 16 | `short` | `ushort` |
| 32 | `int` | `uint` |
| 64 | `long` | `ulong` |

- A signed integer of width `w` ranges from −2^(w−1) through 2^(w−1)−1. An unsigned integer ranges from zero through 2^w−1. A bare decimal integer takes `int`, `long` or `ulong` in that order. `-2147483648` and `-9223372036854775808` include the sign in their range check. Use `U` for `uint` or, above its maximum, `ulong`. Use `L` for `long` and `UL` or `LU` for `ulong`. Suffixes ignore case. Decimal, hexadecimal and binary spellings include `1_000`, `0xFFu`, `0b1000_0001` and `18_446_744_073_709_551_615UL`.
- A value can enter an integer slot implicitly when the whole source range fits. A fitting integer literal can also use the expected type. Binding `var n = 1;` gives the local type `int`. Use `(byte)n` to narrow a computed integer. A known out-of-range literal fails during binding. A value outside the destination range fails with `Overflow` when demanded. In particular `(ulong)n` rejects a negative `long`. Converting the same bits to another signedness is a separate operation.
- An operator on two values of one integer type preserves the width. A fitting literal can take the type of the other operand. Mixed signed `int` and `long` use the existing `long` promotion. A computed `uint` and `int` also fit together in `long`. A computed `long` and `ulong` have no shared width. Check the range and cast explicitly. Arithmetic is checked where each operation occurs. To keep `byte` addition from overflowing before an assignment to `int`, widen an operand before adding.
- `&`, `|`, `^` and `~` operate on the declared bits. `<<` discards bits shifted out. `>>` extends the sign on signed values and `>>>` fills with zeros. Shifts and rotations take an `int` count from zero up to the width minus one. Invalid counts fail with `Bounds`. A word in a condition tests for nonzero at its own width.
- `bit` has exactly two values. Write `0` or `1` where a bit is expected, or use `(bit)n` to check a computed value. `&`, `|`, `^` and `~` on bits produce a bit. Compare with `flag == 1` for a `bool`. Arithmetic requires an explicit integer conversion. Neither `true` nor `false` converts to a bit.
- `word[i]` reads bit `i`, counting from zero at the least significant bit regardless of machine byte order. `word[^1]` reads the most significant bit, including the sign bit. An ordinary index equal to the width, a negative index, `^0` or a distance greater than the width fails with `Bounds` on demand. `word.WithBit(i, digit)` returns a value of the original type. `local[i] = digit;` rebinds a writable local to that result. Each demanded operand runs once. Older aliases and captured values keep their previous value. Parameters, temporaries and read-only captures cannot be assigned this way. `Byte(n)` still constructs `bytes` and indexing `bytes` returns an `int`.
- `char` holds exactly one Unicode scalar. `'🎸'` and `'\U0001F3B8'` denote the same scalar. Use `'\u0041'`, `'\n'`, `'\\'` and `'\''` for escapes. `'e\u0301'` contains two scalars and fails. `(int)c` gives its code point. `(char)n` accepts U+0000 through U+10FFFF excluding the surrogate range U+D800 through U+DFFF. An invalid computed code point raises `InvalidValue`. Characters compare by scalar value and never normalize implicitly.
- Existing user types with the new spellings keep their meaning in their own declaration scope. A variable called `bit` does not change a type annotation. In `(bit) - 1`, an in-scope value named `bit` makes the parentheses grouping. Only a fresh rebuild with a changed interface or artifact needs new downstream pins.

When a counter crosses its maximum value, use an explicit [wrapping operation](../TypesBcl/Binary/README.md#schedule-a-pulse-across-counter-rollover). For example, `WrappingAdd8((byte)255, (byte)1)` returns zero.

To preserve the bit pattern while changing signedness, use a [fixed-width library function](../TypesBcl/Binary/README.md#read-a-word-with-its-declared-type) such as `ReinterpretUInt64`. Choose [invariant decimal formatting](../TypesBcl/Parsing/README.md#format-an-owned-value) for text exchange.

The [primitive model](../ModelLanguage/Format.md#primitive-values) preserves the width, signedness and kind of each operand. The [source checks](../ExpressionChecks/PrimitiveChecks.cs) and [cross-reader checks](../ExpressionChecks/primitives.py) cover old names and pins, bounds, conversions, dormant work, record fields, ordered calls and both execution modes.

### Read one character

`text[i]` and `text[^i]` return a `char` at a Unicode scalar position. For `"A🎸e\u0301"`, `[1]` reads the guitar and `[^1]` reads the combining accent. `CodePointCount` counts four scalars here. `Length` counts five UTF-16 code units. To work with the encoded bytes, index `Utf8(text)`. `CodePointAt(text, i)` still returns an `int`. The [cursor and span library](../TypesBcl/ScalarText/Cursor.md) keeps scalar positions and converts them to UTF-16 offsets for editor selections.

A string accepts one `int` position. Negative positions, `^0` and positions past the last scalar report `Bounds` when read. Strings are immutable. Indexed assignment is a source error. A half-open range returns text. With `s = "a🎸b"`, `s[1..^1]` returns `"🎸"` and `s[^0..]` returns the empty string. Endpoints count Unicode scalars. A combining mark occupies its own position. A reversed or out-of-bounds range reports `Bounds` on demand. Reading a position can require walking the string from the start. Use [the lookup example](../../examples/text/Search.gv) for small alphabets. The [character library](../TypesBcl/Characters/README.md) includes ASCII case conversion and whitespace tests.

### Compare and scan strings

Use an [immutable cursor](../TypesBcl/ScalarText/Cursor.md) to track a
scalar position and its UTF-16 offset, or [build a report](../TypesBcl/ScalarText/Cursor.md#build-a-log-with-ordinary-addition)
by adding strings, characters and formatted values.

`a == b` compares two strings by their exact Unicode scalar sequences. `a != b` is the opposite result. No normalization or case conversion occurs. `"é"` and `"e\u0301"` are different. Ordering, comparison with a `char` and implicit conversion between `char` and `string` are unsupported.

Use `foreach` to read each visited scalar once. [Letters](../../examples/text/Letters.gv) counts up to the first `!`. Its input `"A🎸!stop"` gives 2.

```give
var count = 0;
foreach (var letter in label) {
    if (letter == '!') { break; }
    count = count + 1;
}
return count;
```

The item has type `char`. An emoji may occupy two UTF-16 units. A combining accent has its own visit. A host validates text at the input boundary. The loop itself reads the next scalar only after admission, with no preliminary scalar count. See the [search helpers](../TypesBcl/Characters/Search.gv) and the [portable model](../ModelLanguage/Format.md#character-iteration-and-text-equality).

## Optional text advice

In [Cards](../../examples/learn/Cards.gv), the comment `// give.syntax details json` on `Card` lets the editor check a direct string literal or template at the `details` parameter. [Local services](../EmbeddedLanguages/) use the bound declaration, typed holes and the original source spans. No validation is implied by the type `string`. A missing service or a syntax warning leaves compilation and execution unchanged. Use typed arguments for query values and a serializer for arbitrary JSON data.

## Checked operator trial

In [Penny](../../examples/learn/Penny.gv), `public static Cents operator +(Cents left, Cents right)` opts into checked addition. The second declaration divides a quantity by an `int`. The trial requires a single `int` or `long` field in each participating record. One operand and the result must have the declaring type. The exact ordered argument types select the operation. A similarly named method alone grants no operator. Boolean choice, equality and built-in arithmetic keep their existing rules.

Both operands of a demanded operation must succeed, even if the implementation returns only one. Unrelated fields of an enclosing record can remain dormant. [Resolution and operand checks](../ExpressionChecks/Arithmetic.md) cover mixed signatures, contracts, errors and current limits.

## Required constants

For one imported library, use `./give build-trace --source LIBRARY.gv CALLER.gv` or `./give build-trace --module MODULE.json SHA256 CALLER.gv`. Supply a saved v3 scalar or Console caller, its adjacent project and one directly imported pure library with a single source and no imports. The compiler checks constants before entry selection. A capture can explain a failure even when there is no runnable main. Run the application separately for its result or effects.

In the development extension, choose **Give: Bind Library Consumer** and select the same two inputs. Leave record entries blank. From the caller choose **Give: Replay Compiler Evaluation**. On an exact library operation, **Give: Show Recorded Call or Operation** switches to its initializer in the caller and back. Each replay belongs to one saved selection. Rebind after a pin change and record again after editing. For 0.14.40 use the CLI commands above from the source checkout.

The `give.linked-build.v1` object records `stage` as `compiler`. Check `success` and `diagnostic` even on a successful process exit. A stale pin or invalid file selection can instead fail the command without a capture. `truncated` marks a prefix of at most 4,096 events. The final outcome still covers the complete check. A later operation can fail even when every visible operation succeeded.

Document 0 is the caller and document 1 is the library. `sources` lists the digests of their decoded texts encoded as UTF-8. The other digests identify the supplied files or pin. A known `site` has a zero-based UTF-16 start and length with one-based line and column positions and an exclusive end. `initializerSite` identifies the constant expression being evaluated. A missing site provides no operation location. The [debugging guide](../Editor/DEBUGGING.md#inspect-a-constant-from-an-imported-library) shows the distinction.

To see how a pure `int main(int)` uses a library after compilation, supply an input to `./give trace --source LIBRARY.gv CALLER.gv INPUT` or `./give trace --module MODULE.json SHA256 CALLER.gv INPUT`. For example, [follow the price of 13 labels](../../examples/learn/LabelStudio/README.md#replay-the-price-calculation). A [linked scalar recording](../LanguageChecks/Modules.md#record-a-linked-scalar) follows one execution and preserves its selected sources separately from the plan.

To inspect an initializer, run `./give build-trace Experiments/Editor/examples/Squares.gv` or choose **Give: Replay Compiler Evaluation** in VS Code. A successful capture can describe a failed initializer. Check the JSON `success`, `diagnostic` and `truncated` fields. The [walkthrough](../Editor/DEBUGGING.md#follow-a-constant-into-the-running-program) contrasts this with the runtime scalar recording.

`const` requires computation during the build. A helper may read other
constants, call closed source functions and use checked loops. Its normal
guards, short-circuiting, contracts, recovery and iteration order apply.
A projected field can leave a sibling dormant. Publishing a whole constant
requires every field, including nested fields and validators. See the
[two-file pricing example](../../examples/pricing/README.md) and
[FastId's inverse alphabet](../../examples/fastid/scalars/built/Alphabet.gv).

An invalid initializer fails the build, including in a private declaration
with no readers. A cycle, borrowed result or reference to a host operation
cannot produce a build value. The checked evaluator has no ambient file,
network or clock access. A failed check never becomes runtime initialization.
Only an independent export or runtime dependency keeps a builder in the
deployed model. Reading a named value can still use a retained call.

Use these options after `check`, `plan`, `analyze`, `freeze`, `pack`, `link` or `package`.
For a compound check put them after `--package`, `--pack` or `--link`.
In a package place them before the first library or module argument.

| Option | Default | Unit |
| --- | ---: | --- |
| `--const-slots` | 16,777,216 | Checked slots reserved for the graph and entered frames |
| `--const-iterations` | 1,048,576 | Iterations actually entered, including nested loops |
| `--const-bytes` | 67,108,864 | Logical data produced and scanned, including failed scans and four bytes per line boundary |
| `--const-output` | 16,777,216 | Published scalar widths and variable payload bytes across declarations |

Limits are nonnegative. Zero allows no work of that kind. A batch of pinned
libraries shares one validation budget. The subsequent linked source snapshot
has its own budget under the same policy, including library declarations.
Incremental builds charge reused results too. `GV2080` identifies the exhausted
resource. A recovery expression cannot catch it. These are reproducible
work counts, independent of process memory and request quotas. The separate
1 MiB per-body and 8 MiB aggregate inline storage limits still apply. An
oversized constant can report `GV2024` even with higher build budgets.

The first source versions for checked build functions are `give.bundle.v18`
and `give.module.v9`. Frozen `lines` values need `give.bundle.v19` or
`give.module.v10`, even in unused declarations. Executable plans use the
least existing representation for the resulting data. Earlier readers
and rebuild paths keep their original capabilities. A changed dependency
can change the compiled value and requires checking downstream pins.

## Frozen lines

The [invitation list](../../examples/text/Roster.gv) uses an ordinary
helper to split, trim and remove blank lines. The compiler saves the three
initial names. Each request adds its replies and removes duplicates in
first-occurrence order.

```sh
./give test examples/text/Roster.gv
printf 'Ana\nSam' | ./give run examples/text/Roster.gv -
```

Read the JSON result as `"Jo\nAna\nÉva\nSam"`. The repeated Ana produces
one entry. Changing the second spelling to `ana` adds another entry.
Equality is ordinal. A composed letter and its decomposed spelling stay distinct.

A `const lines` value may also be a field of a nested record. Empty lists and
empty items are different. Each item costs four length bytes plus its UTF-8
bytes. Each list admits at most 65,536 items. The regular inline limits apply
to [the entire encoded value](../ModelLanguage/Format.md#frozen-lines).
The editor shows the count and encoded size. Both .NET execution modes
and the independent JavaScript reader accept the stored value.
The numeric deployment targets reject a retained `Lines` activity with
`GV3010`. A constant builder may consume lines and publish just a number
if only the number is needed at runtime.

## Immutable byte tables

The [HexDigit example](../../examples/text/HexDigit.gv) encodes the digits once, when the program builds.

```csharp
private const bytes Digits = Utf8("0123456789abcdef");

public string main(int value) {
    var octet = (int)(byte)value;
    var high = (char)Digits[octet >> 4];
    var low = (char)Digits[octet & 15];
    return "0x" + high + low;
}
```

Run `./give test examples/text/HexDigit.gv`. Input 42 returns `"0x2a"`. Input 256 overflows at the checked cast before the table is read. Try `Unhex("0")` as the initializer. An invalid encoding fails the build even if no runtime code asks for the table. Within a valid conditional expression only its selected branch has to produce a value.

The compiler can also build a constant with `Byte`, `Unbase64`, `ConcatBytes`, `ReplaceByte` and `Retain` over a checked slice. A view cannot be the result. The saved [byte activity](../ModelLanguage/Format.md#immutable-byte-constants) owns its bytes. Returning them to a mutable caller gives that caller a copy. A repeated read in a retained package can still count as a call. There is no runtime hex or UTF-8 conversion for the table itself.

### Large tables in a standalone reader

A [typed reader](../../examples/tables/Typed.md) can declare `private const FrozenArray`, `FrozenSet` or `FrozenMap`. Each declaration supplies a count and names the checked functions that produce its rows. Use `Count` for every kind, `Contains` for sets and maps and indexing for arrays and maps. The reader processes a separate, pinned table. [Inventory](../../examples/tables/Inventory.gv) and [Catalog](../../examples/tables/Catalog.gv) demonstrate a 4 MiB payload and validated record values. The table commands below also accept typed source for checking, freezing and execution. Numeric deployment applies only to byte readers.

The experimental [frozen table build](../../examples/tables/README.md)
accepts a private `const FrozenBytes` initialized by
`FreezePages(count, Page)`. The count is a closed `int` expression.
The named function has signature `bytes Page(int index)`. The compiler
checks every page and stores equal byte content once. Each visit and
each owned result consumes the normal build budget. A page is at most
1 MiB. A table can span many pages.

Use `give check` to verify the source and `give freeze` to publish it.
Keep the approval printed by the trusted build and supply it to
`give frozen`. The reader checks even unused table references before
accepting requests. Indexing, ranges, bounded `Retain` and root byte
`foreach` retain the normal demand and failure rules. Use `build-frozen`
or `publish-frozen` for [numeric deployment](../../examples/tables/README.md#compile-a-numeric-reader)
of an approved reader. The host passes only the dynamic arguments.

## Byte indexing and ranges

Use [Unwrap](../../examples/learn/Unwrap.gv) to try a complete example. `data[i]` reads an unsigned byte as an `int`. `data[lo..hi]` borrows the bytes from `lo` up to but excluding `hi`. Either bound can be omitted. The default start is zero and the default end is the current length. On `ABCD`, `data[1..^1]` gives `BC` and `data[1..^1][^1]` reads 67 for C.

```text
index       = receiver "[" ( endpoint | [ endpoint ] ".." [ endpoint ] ) "]"
endpoint    = [ "^" ] expression
```

Brackets bind as tightly as member access. Supply an `int` expression for each distance, using `Narrow` explicitly for a `long`. A leading `^` measures the entire expression from the current end. A caret between operands keeps its bitwise meaning. `data[^0..]` is empty, `data[^0]` fails with Bounds. Both endpoints must be within the current receiver, and the start cannot exceed the end. These checks preserve arithmetic faults in the endpoint expressions themselves. Receivers and supplied endpoints are evaluated at most once per invocation. An unused invalid range remains dormant.

A `view` can be sliced again or passed to `ByteCount`, `ByteAt` or `Retain`. Use `Retain(view)` to obtain independent bytes before publication. A retained call or host signature cannot pass a view, including in a record. `ReplaceByte` returns a new owned value. `GV2030` marks a missing distance, `GV2031` a receiver without positional access and `GV2032` a non-integer distance. `Count(lines)` supplies no index. A streaming cursor never gains an implicit traversal to satisfy a count. Choose `CodePointAt` for Unicode scalar positions or convert with `Utf8` to use byte units. See the [collection contracts and lifetime checks](../ExpressionChecks/Ranges.md).

## Blocks and assignment

The same block works as a function body, a branch, a loop body or an ordinary statement. This grammar shows the common forms. The loop headers appear below.

```text
body        = "{" { statement } "}"
statement   = body | "var" name "=" ( expression | lambda ) ";"
            | type name "=" expression ";" | name "=" expression ";"
            | name ( "++" | "--" ) ";" | name compound expression ";"
            | branch | loopHeader body | exit | "return" expression ";"
            | ( "serial" | "par" ) name body | orderedCall ";" | updateCall ";"
updateCall  = "mut" name "." name "(" [ arguments ] ")"
            | [ name "." ] name "(" [ arguments "," ] "mut" name [ "," arguments ] ")"
lambda      = "(" [ parameters ] ")" "=>" ( expression | body )
branch      = "if" "(" expression ")" arm [ "else" ( arm | branch ) ]
arm         = body | exit | "return" expression ";"
compound    = "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^=" | "<<=" | ">>=" | ">>>="
exit        = ( "break" | "continue" ) ";"
```

```gv
int main(int boxes) {
    if (boxes < 0) { return 0; }
    var cost = boxes * 6;
    var beforeDiscount = cost;
    if (boxes > 10) {
        { var discount = 4; cost = cost - discount; }
    }
    return cost;
}
```

- A name becomes visible after its initializer. A local ends at the closing brace. Two disjoint blocks may use the same name. Reject hiding a live name, using a binding before its declaration and reading a local from an adjacent arm. Named `serial` and `par` regions retain their historical behavior of sharing names with their enclosing scope. A bare block inside either region still owns its locals.
- An assignment supplies the next value of an existing writable local. Earlier aliases keep their previous value. For 11 boxes, `beforeDiscount` still denotes 66 and the function returns 62. Returning `discount` outside its block gives `MS5105`. An ordinary parameter or iteration variable is read-only. Use a new local to hold a changed value.
- A local update such as `total += price;` uses the current value of `total` and the ordinary `+` operator. The same assignment checks apply as for `total = total + price;`. Standalone `i++;` and `i--;` use one as the second operand. These forms are statements and cannot be substituted for an expression. A text accumulator can use `+=` with an `int`.
- The compiler checks all paths. It joins values from the branches that can continue, preserving the entering value for an unchanged name. Bare braces impose no work or ordering. A selected path still owes its validators, ordered writes and explicit serial work. An early return skips its suffix, including effects.
- A branch may contain a single return without braces. For example, `if (n == 0) return 0;` can precede a calculation. A [generic guard with one fallback](../ExpressionChecks/GenericGuardChecks.cs) checks the same way as an explicit `else`. Other statements in a branch still need braces except for loop exits.
- `GV2040` marks a reachable exit without a return. `GV2041` marks a statement after an unconditional transfer. `GV2042` means an exit has no loop in this function. `GV2043` marks a missing or read-only assignment target. The current parser accepts at most 128 nested block levels. See the [scope cases](../LanguageBreadth/Blocks.md).

## Update a receiver or argument

Use a marked statement to replace one caller binding. In [Adjustments.gv](../../examples/learn/Adjustments.gv), `Standard` is a checked constant. The first call adds 75 cents to the local order. The second discounts the new value.

```gv
var order = Standard;
mut order.Charge(75);
var before = order;
Discount(discount, mut order);
```

Declare a writable record receiver with `mut operation void Charge(int amount)` and assign to `self`. A function such as `private void Discount(int amount, mut Receipt order)` can assign to `order`. A read-only receiver can instead take one writable argument. The implicit result at the end of either body is the final target value. Omit `return`. A call must be a complete statement.

Exactly one marker selects a bare writable local or a forwarded marked argument of the exact type. It cannot select a constant, ordinary parameter, loop variable, borrowed view, captured binding, field or indexed element. Operands and earlier aliases see the old values, including a second appearance of the target in the same call. The call produces an ordinary checked replacement. Unused pure work remains lazy. Explicitly ordered work keeps its ordering and requires its normal authority.

This preview accepts owned scalar, array and concrete record values in concrete helpers and record operations. Marked functions cannot serve directly as service entries, generic helpers or callback implementations. A wrapper with an ordinary signature can call them. [Run the checks](../UpdateChecks/README.md) for source modules, pins, host limits, updates in a build and deployed plans.

## Local functions

A typed lambda in a `var` initializer declares a local function. In [Tickets](../../examples/learn/Tickets.gv), `var early = (int count) => { ... };` uses a block and `var regular = (int count) => count * price;` uses an expression. Both infer an `int` result. Write `() => expression` for no arguments. A block must return on every reachable path. Each local function owns its returns and loop exits.

The function captures the current binding. Assigning a new `price` leaves the old producer available to `early`. Captures are read-only. The value is still lazy. A captured `Fee()` can be shared by two calls. Moving the read into the body creates a separate producer per call. The surrounding scope must already permit the effect.

Invoke a local function by name after its declaration. Passing it around as data, assigning its captured variables and returning a borrowed `view` are unsupported. Use `Retain` before capturing a slice. See [local calls, effects and limits](../ExpressionChecks/Lambdas.md) for error codes and model checks.

## Finite loops

Declare any locals you want to carry before the loop. A body can contain branches, more loops, declarations and assignments. A reference after the loop sees the final value. An earlier alias still denotes the original producer.

```gv
var total = 0;
for (var i = 0; i < weeks; i++) {
    total = total + 5;
}
```

[Weekly savings](../../examples/learn/Savings.gv) starts at zero. The header accepts `var` or `int` and increments the same index by one. To resume partway through a collection, supply the first index directly.

```gv
int SumFrom(int[] rows, int first) {
    var total = 0;
    for (var i = first; i < Count(rows); i++) {
        total = total + rows[i];
    }
    return total;
}
```

For a demanded loop, Give evaluates the start and exclusive end once, in that order. Both are signed `int` values. If the start reaches or exceeds the end, the body does no work. Negative starts are legal. A negative array subscript still fails `Bounds` when read. The upper bound can't refer to a local updated by the loop. Save that value in a separate binding first.

The [shift example](../NumericHost/examples/Duty.gv) uses a starting date supplied at runtime. Even when the endpoints span the entire signed domain, `break` can stop after a handful of days. The [visit quota](../ModelLanguage/Loops.md#start-at-a-signed-index) charges only visited days, including the day that breaks. The `for` header uses a strict `<` test and a unit increment.

### When a later visit replaces a value

Consider this loop with `n = 2`.

```gv
var price = 7;
var visits = 0;
for (var i = 0; i < n; i++) {
    visits++;
    price = if (i == 0) { 4 / i } else { 9 };
}
return if (visits < 0) { 0 } else { price };
```

The first price would divide by zero. The second visit replaces it
without reading it. Give carries `price` and `visits` as separate fields,
so this returns `9`. With only one visit, reading the price reports
`DivisionByZero`.

Two changes can make that first price mandatory.

* Put `serial visit { price = if (i == 0) { 4 / i } else { 9 }; }` in
  place of the assignment. Each executed visit has to finish the update.
  Marking the enclosing function `serial` orders the loop statement with
  its neighbors. That alone leaves the intermediate price dormant.
* Remove `visits` and return `price`. The existing single-scalar loop
  evaluates its initial value and settles each update. This also applies
  to a single array backed by one column. Changing the number of carried
  values can therefore change which failures you see.

Use an explicit `serial` region inside the loop if every update must
succeed. The [loop tests](../ExpressionChecks/BlockChecks.cs) cover all
four forms for zero, one and two visits.

### Advance a cursor

Use `while` when the next position depends on what you find. Here a pair
of bars counts as one escaped separator. A single bar ends the scan.

```gv
int FirstBar(int[] codes) {
    var i = 0;
    while (i < Count(codes)) {
        if (codes[i] == 124) {
            if (i + 1 == Count(codes) || codes[i + 1] != 124) { break; }
            i += 2;
            continue;
        }
        i++;
    }
    return i;
}
```

Start with an `int` local. The first test must be `cursor < end`. Use a
fixed integer, a reference, or `Count` or `Length` of a reference as the end.
Bind more complicated bounds before the loop. Append short-circuit tests
with `&&`. [FirstField](../TypesBcl/ScalarText/checks/FirstField.gv)
uses this to stop at a Unicode scalar boundary. The
[packing example](../NumericHost/examples/Packing.gv) also stops at a load limit.

Every path around the loop must increment the cursor with `++`, `+=` or
`i = i + k`. Use a positive `int` literal, or save a step and check that
it's positive before adding it. A `continue` needs the same progress. A `break` or `return` can leave at the current position.
A step can overshoot the end. Checked arithmetic still applies. An update
inside a nested loop alone can't prove progress because it may run zero times.
`GV2138` points to an unsupported condition, `GV2139` to missing progress
or an unsafe update, and `GV2034` to a changing bound.

For variable-length records, read the width once. A failing check can
exit before the update. In [Pages](../TypesBcl/Binary/Pages.gv) a record
contains its own width and a tag. A width of zero ends the page.

```gv
var end = ByteCount(data);
var position = 0;
while (position < end) {
    var width = data[position];
    if (width == 0) { break; }
    if (width < 2 || width > end - position) { return Require(false, 0); }
    position += width;
}
```

The last check proves `width >= 2` on the path to the update. A guard
like `while (i < end && stride > 0)` also works. Use the same saved name
on both sides of the check. A second call might give a different answer.
Give currently requires the stride binding to stay unchanged inside the
loop. A fresh local in each visit can hold a different stride every time.

A visit starts when the cursor is below the end. It consumes one unit of
the host budget even if a further `&&` condition stops the loop. Reaching
the end or stepping past it spends no extra visit.

### Finish with a bounded call

A function can return a call to itself when Give can prove the remaining
distance shrinks. In [Rental](../NumericHost/examples/Rental.gv) each
day adds interest and one share of a fee.

```gv
int Charge(int balance, int daily) {
    return balance + balance / 100 + daily;
}

int Close(int left, int balance, int daily) {
    if (left <= 0) { return balance; }
    return Close(left - 1, Charge(balance, daily), daily);
}
```

`Close(3, 1000, 120 / 3)` gives `1151`. With no days left,
`Close(0, 300, 50 / 0)` returns `300`. The base case never needs the
daily fee. Each new argument sees all the previous parameter values, so
`Swap(b, left - 1, a)` exchanges the two values in one step.

Use a plain, pure function with one conditional and one direct self-call
as the entire result of one branch. On the continuing path, an `int`
parameter must be below a fixed limit and increase, or above it and
decrease. Write the parameter on the left of the comparison. The limit
can be an integer literal or a second `int` parameter passed on unchanged.
Use a positive integer literal for the step. Checked overflow during
a jump still fails.

After the bound test you can add more conditions. For example,
`if (left <= 0 || paid >= 6) { return paid; }` stops when a cap is
reached. Equivalently, put the recursive call in the true branch of
`if (left > 0 && paid < 6)`. Check the bound first. A test like
`left > 0 || paid < 6` on the continuing path would allow a transfer
when the counter is already zero.

Each bound check that enters the range spends one loop visit, including
a visit that stops at a further condition. Reaching the end spends none.
The number of transfers doesn't increase the host call stack. The first
form accepts scalar parameters and results. Keep records, views,
generic declarations, explicit contracts, serial operations and host
calls outside the recursive function. Other cycles, including a call
with work remaining after it, still report `MS5110`. Use a
[typed stack](../../examples/collections/growth/README.md) to keep
pending work explicitly.

### Visit each element

```gv
var total = 0;
foreach (var quantity in data[1..]) {
    if (quantity == 0) { continue; }
    if (quantity == 255) { break; }
    total = total + quantity;
}
```

Evaluate the source of `foreach` once. An owned byte sequence or a local view yields integers from 0 to 255. A [string](#compare-and-scan-strings) yields Unicode scalars as `char` values. A typed array yields its declared element type. Use `var` to infer the type or name it explicitly. A `foreach (char c in text)` visits scalars. `foreach (int b in Utf8(text))` visits bytes. A mismatch reports GV2034. The loop variable is read-only. Replacing the array in the body leaves traversal on the original snapshot. An exit guard accepts either braces or one `break;` or `continue;`. Both preserve the accumulated value and skip the remaining statements in that iteration. A break ends traversal immediately. [The scanner](../ExpressionChecks/Scan.gv) also captures a calculation that runs once, only if a priced line needs it.

- In [Orders](../../examples/learn/Orders.gv), two loops share `subtotal` through nested blocks. `continue` moves to the next visit of the nearest loop. `break` leaves that loop. Both keep assignments that already happened. A `return` ends the function through every enclosing loop. Statements after the transfer stay dormant on that path.
- A loop may carry owned scalar locals, including the integer widths, `bit`, `char`, `bool`, `string`, `bytes` and `lines`. An input record can stay in the enclosing scope. Read its fields directly, including inside a local function. For a borrowed view, use `Retain(view)` before capture. The index and body locals go out of scope at the closing brace.
- A writable local may hold a concrete record from the current source or an import. In [Carry.gv](../CollectionContracts/Carry.gv) the assignment `r = Charge(r.lines, r.total, "Z", 2);` replaces the receipt. Each later read still checks its validators. A field can stay dormant until demanded, even on a single-field record. A complete constant must validate every field. Parameters remain read-only. Borrowed views, options and recovery results cannot serve as writable record accumulators.
- [Record loop state](../ArrayLoopChecks/README.md) uses existing block operations. Source carrying a record without array storage needs `give.module.v16` or `give.bundle.v23` even if the loop belongs to an unused helper. `GV2092` rejects this feature under old lowering. Array updates that require independent lengths follow the [array rules](#what-gets-checked).
- A loop can return an owned scalar or a concrete record. For example, [the digit scanner](../../examples/fastid/library/Parse.gv) returns a typed failure on the first bad character. A return reserves one flag and one position for each scalar leaf of the result. A loop carrying a record array can also need its length and the separate validation checks for nested records. A record that can become an array element needs a position to preserve construction across the loop. Multiple writable arrays can travel together. Each update reads the latest binding, while earlier aliases keep their original values. The combined state must fit the model operand and plan budgets. `GV2044` reports an unsupported return type. Reading a field still requires its validators. Other fields can remain dormant until requested. A [full service reply](../RequestHost/README.md) demands every field.
- A pure loop is demanded through its result. A demanded scalar loop evaluates its source and initial value even for zero steps. In the [multi-value model](../ModelLanguage/Blocks.md) the fields have separate demand. A read can stay dormant. Explicit serial work and ordered calls create mandatory completions. One ungrouped ordered resource is supported per loop. Unknown-length streams remain open.
- `GV2033` marks an unsupported header. `GV2034` points to a wrong source type or changing bound. `GV2035` rejects an invalid accumulator, capture or step. A wrong update type uses the same conversion rule and `MS5109` as an ordinary return.
- A million iterations are permitted. Checked overflow, a host quota or cancellation can stop execution. The [model contract](../ModelLanguage/Loops.md) separates resource policy, proof effort and the legacy fold limit.

[Freight](../../examples/learn/Freight.gv) reads `order.rates.first` on the first visit and `order.rates.extra` on later visits. A zero count demands neither price. Changing the extra rate from `4` to `1 / 0` still gives `7` for a single parcel and fails on two. A repeated read shares its producer. The record's validators still run on demand. Validation at a public input boundary still applies even to unused fields.

A loop that writes a total carries that scalar from one visit to the next. A read-only input can be a whole record. The compiler passes a direct path as a lazy field reference. When a helper, local function or strict observation needs the record shape, the step can assemble it from lazy references. Ordinary free calls can leave siblings dormant. A member still owes its receiver. This does not permit assignment to a captured record, a captured borrowed view, or a bound that changes during iteration.

A retained step can carry all fields of a record plus the state and index. Give projects individual fields when the loop only needs those values. [Field controls](../ExpressionChecks/captures.py) replay both portable model encodings, the independent JS reader and the source bundle.

## Demand, failure and completion

[When a Give program waits](Async.md) describes the proposed asynchronous entry contract and the fulfillment example used to test it.

A value can be ready while an earlier obligation still blocks use. A projection can demand one producer without demanding its siblings. A serial predecessor, whole-product handoff or publication can require all fields. A guard selects a path, a successful predecessor grants permission, and a result supplies data. These edges have different meanings. See [the observed booklet trace](README.md#quote-a-print-job) and [the retained call model](../Computation/ApplicationBoundaries.md).

`Require(test, value)` demands the test first. `Attempt(expr)` returns a typed outcome. Inspect `ok` and `error` or call `Resolve(outcome, OnValue, OnError)`. `Recover(expr, fallback)` selects the fallback only on a recoverable value failure. Results use 0 for success, 1 for overflow, 2 for division by zero, 3 for bounds, 4 for a failed contract and 5 for invalid data. Bracket syntax reports `Bounds` (3) on out-of-range positions. Two earlier library operations have different failure codes. `CodePointAt("", 0)` gives `Bounds` (3), while `ByteAt(Utf8(""), 0)` gives `InvalidValue` (5). Programs reading `error` can observe the difference. [The checked operation](../MapExecution/ScalarRunner.cs) and [legacy expectations](../LanguageChecks/StateChecks.cs) preserve that behavior. Invalid plans, malformed caller inputs and unrelated completion obligations are outside that recovery boundary. An optional value uses `Optional` and an absence handler. [Record results and handlers](../LanguageChecks/RecordPublication.md) describe complete publication.

### Fold a bounded sequence

Use `Fold(count, seed, Step)` for zero-based indices or `FoldBytes(bytes, seed, Step)` for unsigned byte values. Write the step as a pure function taking the current state and an `int`. Its result must have the same type as the state. A scalar or a concrete flat record can carry state. For example, this function computes 381 for the bytes 01, 7D and FF.

```give
namespace Totals;
private record Pair { int sum; int visits; }
private Pair Advance(Pair state, int item) {
    return Pair(state.sum + item, state.visits + 1);
}
public int Total(bytes data) {
    return FoldBytes(data, Pair(0, 0), Advance).sum;
}
```

Both forms check the source size first. A count below zero or a size above 65,536 fails with Bounds. Even for zero visits, all seed fields must succeed. Each visit checks the next state's fields in declaration order and stops at the first failed field. This makes a fold stricter than ordinary field selection. The step and its helpers cannot use host hooks, iterate or perform another fold. An outer `for` may use a fold. Only that outer loop consumes ordinary visit quota. A fold in a required constant also spends the build's iteration budget.

The [retained fold contract](../Computation/ApplicationBoundaries.md#retained-folds-in-giveentriesv18) covers imported steps and call limits. The [model listing](../ModelLanguage/examples/Folds.gasm) shows both forms with the same step.

### Process a stream

`Decode(lines, Numbers.Int32)` starts a collection. Pass a named unary integer helper to `Map` or `Filter`, optionally apply `Take`, and reduce with `Sum` or `Histogram`. Bounds must be closed. Filtering preserves survivor order. The prefix is global. Decoding a rejected suffix cannot invalidate a completed prefix. [Streams and packet segments](../RecordRunner/) specify the allowed linear chains and explicit wrapping stages.

### Recover an owned value

Use `Attempt` to inspect a checked failure once. In [HexInput](../../examples/text/HexInput.gv), the input `"00Ab"` prints `00ab`. The input `"0g"` produces a message and exit status 1. Try `./give test examples/text/HexInput.gv`.

```give
var decoded = Attempt(Unhex(input));
if (decoded.ok == 0) {
    Console.WriteLine("Expected pairs of hex digits.");
    return 1;
}
Console.WriteLine(Hex(decoded.value));
return 0;
```

For an owned scalar, `ok` is an integer (1 on success), `error` is the failure code and `value` is the checked result or its default. Inspect the tag to distinguish success with empty bytes from failure. `Optional(test, payload)` supplies integer `hasValue` and `value`. An absent payload stays dormant. A present payload can still fail. Only `Attempt` and `Recover` handle value errors. A private helper can take the corresponding `BytesResult` or `IntOption`. For a public or internal signature, define a named record with the intended fields, as in [the parsing library](../TypesBcl/Parsing/README.md).

### Recover a record

A record can contain a value that fails when you ask for it. Reading just the first field can succeed. `Attempt` checks the complete record so that a success covers every field.

```give
namespace Invoice;
private record Charge { int basePrice; int perGuest; }

private ChargeResult Price(int guests) {
    return Attempt(Charge(7, 8 / guests));
}

public serial int main(int guests) {
    var price = Price(guests);
    if (price.ok == 0) { return 0 - price.error; }
    return price.value.basePrice + price.value.perGuest;
}
```

Two guests give `11`. Zero guests give `-2` because division by zero in the second field fails the attempt. Asking for `price.value` on that path would raise `Contract`. To choose a complete replacement instead, use `Recover(Charge(7, 8 / guests), Charge(0, 0))`. With zero guests even its first field is zero. `Require(guests > 0, Charge(7, 8 / guests))` checks the condition before making any field available.

The same rules apply when the [package keeps the helper as a call](../LanguageChecks/RecordPublication.md#recovery-in-a-retained-package). Give checks fields in declaration order and stops at the first failed field. A serial caller waits for the helper’s result, including any work the helper itself made mandatory. A failing statement before the call still fails. The implicit `ChargeResult` can cross a private helper boundary. Choose an explicit record for a reusable public signature.

Keep host effects outside the attempted expression. A saved read can supply a value. Observing an arithmetic failure on that value leaves other uses of the original producer unchanged. Host failures, cancellation and resource limits propagate. A previous ordered callback stays observable. Borrowed values need ownership before capture. See the [model and a hand-authored example](../ModelLanguage/Format.md#retained-value-recovery).

## Applications, effects and deployment

A library can declare `read int OnHand(int shelf);` and use that read in just one branch. Importing the library and calling its public function preserves that choice. A local branch can answer without contacting the provider. A package's selected entry must still have the required binding before execution. Pack and inspect never contact it.

Run the [Bookshop example](../LibraryDesk/README.md) to pin the library, inspect the compiled entry and its local table, and use `give test --package` with saved values and expected failures. The ordinary `give test` path checks a single project. For imports supply the explicit pins to the package command. An approved local table supplies one named integer lookup, which can be used repeatedly. An absent row is a host error. This route does not supply a write binding.

A package retains qualified bodies and separate invocation state. An ordinary function may wrap an ordered host operation. Local and imported callers can pass records and return structured results. At packaging time the compiler expands the ordered calls into the selected entry, preserving the host name, resource, guard and predecessor of each operation. A saved result shared by several projections performs its effect once. Earlier ordered failures block dependent work. The [HTTP example](../TypesBcl/Http/README.md) calls `Give.Http.Send` through ordinary wrappers under explicit host grants. An ordinary, acyclic helper can wrap demand-driven reads. For example, [a shipping quote](../ShippingQuote/README.md) checks its input even when a caller asks only for the original ticket. A request for availability also demands the rate for a nonlocal zone. Two projections of one saved result share the read. Two calls are separate occurrences. An entry can pass the result of a read-only helper to an ordered operation. In [a batch order](../LibraryDesk/Batch.gv), two calls to a pinned library can look up different shelves before one save. An ordinary helper that itself combines reads and ordered operations still cannot be called across this boundary (`GV4003`). Expanded effectful bodies stay together. An expansion that cannot fit the package byte budget reports `GV2039`. Pure constants, proof predicates and private recovery expressions cannot acquire these effects. `read long Header();` permits a demand-driven read. `ordered calendar long Publish(long ticks);` declares a sequenced claim. All providers must link with matching signatures and claims even on dormant paths. The [resource contract](../Computation/Resources.md) covers multiple groups. An acknowledged effect is distinct from durable commitment. The [calendar host](../RequestHost/) stages a result and publishes only after successful completion. [The receipt example](../PlatformStudy/) uses a separate filesystem guarantee for retry.

For local package builds, set optional source budgets with `--units`, `--source-bytes` and `--declarations`. The byte budget covers the complete UTF-8 snapshot, including pinned sources. A single file can use the full allowance. Public entries and private helpers share the available byte array storage. Individual bodies can exceed 256 slots. Use [explicit build allowances and catalogs](../ScaleChecks/README.md#building-and-serving-a-catalog) for larger applications with independent pure route families. Calls beyond the static proof budget keep their runtime checks. Optional request limits count demanded calls and actual loop iterations separately. Before expansion the compiler checks every declaration, then follows values, guards, validators, captures and completion obligations from the selected roots. Uncalled helpers and unused pure locals can disappear. Folds and loops have separate step graphs.

Write a long decision as ordinary branches and early returns. Give can keep a pure helper as a call when expanding it would make the caller too large. If the function itself exceeds 256 activities, the compiler can [split it into private functions](../ScaleChecks/README.md#when-a-function-exceeds-256-activities). This also works inside a loop. You don't need to add a one-iteration loop to separate branches.

A split can carry several updated locals. Asking for one value leaves the other calculations lazy. A generated call inside a skipped branch consumes no calls. Executed helpers count against the host call budget and leave the original loop visit count unchanged. The compiler looks for cuts with up to 32 inputs. If no safe cut exists, the verified entry package keeps the remaining body intact. Older tools can reject these wider packages.

A standalone build starts at `main`. A package exports public application functions with built-in signatures by default. Select specific routes with repeated `--entry` and `--record-entry` pairs. Once selected, only named routes are exported. Imported pinned modules may supply dependencies but cannot become application entries. When a scalar expansion exceeds the implementation budget, supported pure applications can use [retained calls and bounded continuations](../ScaleChecks/README.md). The compiler reports a target error if a required operation cannot be represented. A [composition](../CompositionChecks/) links already checked scalar plans at full-value boundaries. Use it for folds and typed recovery inside a service, as in the [timed booking](../../examples/periods/#book-by-duration).

| Give implementation | Portable operations | Runnable consumer |
| --- | --- | --- |
| [Decimal](../../examples/give/Decimal.gv) | Checked fixed decimal arithmetic and rounding | [Billing](../../examples/billing/) |
| [UUID](../../examples/give/Uuid.gv) | Byte layout, bit operations and validation | [UUID checks](../UuidChecks/) |
| [Calendar](../TypesBcl/Calendar.gv) | Month text, Unicode conversion and duration parsing | [Timed booking](../../examples/periods/TimedBooking.gv) |
| [Incursa.Time](../../examples/periods/Periods.gv) | Validated instants and half-open periods | [CLI and service](../../examples/periods/) |
| [Print.Press](../../examples/print/Press.gv) | Predicate and handling cost over a bounded stream | [Queue](../../examples/print/) |

Use the [deployment matrix](Matrix.md) and [numeric ABI](../NumericHost/) before choosing a backend. `give.numeric.v1` covers checked `int`, `long` and `bool` values. [Version 2](../NumericHost/#givenumericv2) adds all integer widths, `bit`, `char` and numeric indexing. The CSV input for a character is its scalar number. It also supports [counted loops](../NumericHost/#counted-loops) carrying one numeric or Boolean state per step. Choose the interpreter when per-visit cancellation or quotas are required. Unsupported operations are rejected during build. [Independent JavaScript](../PipelineJS/) accepts additional portable plans. [Direct model authors](../ModelLanguage/) can build and verify a checked entry without Give. Its experimental compact and textual representations cover a declared subset. Readers preserve the older project and plan semantics. Use [the migration checks](../LanguageChecks/Migration.md) before changing a wrapping stage or legacy manifest.
