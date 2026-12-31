# Give each token its own trivia

A token can carry the whitespace and comments that precede it. In this
example [Tokens](Tokens.gv) builds a sample for `x +/*note*/y`. The input
controls how many spaces appear before the plus sign.

```give
public record Token {
    string text;
    Trivia[] leading;
}

public record LexResult {
    Token[] tokens;
}
```

For input `3`, the three tokens have different amounts of trivia.

| Token | Leading items | Width in UTF-16 units |
| --- | --- | --- |
| `x` | None | 0 |
| `+` | Three separate spaces | 3 |
| `y` | One comment, `/*note*/` | 8 |

Offsets refer to the original text. The `x` is at offset 0, the spaces
are at 1, 2 and 3, and the comment begins at 5. Removing trivia keeps the
source positions on the surviving items.

[Highlights](Highlights.gv) accepts the whole `LexResult`. Its `Width`
function walks the two levels using nested `foreach` loops. Its `TrimPlus`
function replaces the middle token with a copy that has an empty trivia
array. [Layout](Layout.gv) measures how much space that removed.

```give
var original = Sample(n);
var trimmed = TrimPlus(original);
return Width(original) - Width(trimmed);
```

The original still measures 11 and the trimmed copy measures 8. The
difference is 3. The calls pass typed values directly. You don't need a
host script, delimiters, offsets into a shared payload or a decoding step.

## Run from source

From the checkout root with .NET 10, run the [nine saved cases](Layout.gv.tests.json)
and try three spaces.

```sh
t=examples/collections/trivia
set -- --package --entry Layout.main --source "$t/Tokens.gv" --source "$t/Highlights.gv"
./give test "$@" "$t/Layout.gv"
printf '3\n' | ./give run "$@" "$t/Layout.gv" -
```

Expect `"3"`. A zero gives `"0"`. A negative count fails the precondition.

## Pack both libraries

Stay in the same terminal. The two files below store versioned libraries
for the compiler. No token data goes into those files at runtime.

```sh
d=$(mktemp -d)
trivia_pin() {
    shasum -a 256 "$1" | cut -d' ' -f1
}
./give pack Tokens "$t/Tokens.gv" > "$d/tokens.json"
set -- --module "$d/tokens.json" "$(trivia_pin "$d/tokens.json")"
./give pack "$@" Highlights "$t/Highlights.gv" > "$d/highlights.json"
set -- --package --entry Layout.main "$@" --module "$d/highlights.json" "$(trivia_pin "$d/highlights.json")"
./give test "$@" "$t/Layout.gv"
printf '33\n' | ./give run "$@" "$t/Layout.gv" -
```

Expect all nine cases to pass again and the last command to print `"33"`.
Try changing `Layout.main` to return `Width(trimmed)` and repeat the last
command. It should print `"8"` because the comment belongs to the last
token. Restore the original return statement to run the saved cases again.

To try a hand-written token list, [run a component directly](../../../Experiments/ArrayChecks/Components.md#run-and-test-a-function-from-the-checkout).
You can test `Highlights.Width` with [these cases](Highlights.gv.tests.json)
without building a separate caller.

The example uses pure Give modules and a scalar application entry.
[Module rules](../../../Experiments/LanguageChecks/Modules.md#collections-inside-array-elements)
cover ownership, sizes, validation and supported boundaries. The
[regression tests](../../../Experiments/ArrayChecks/NestedCollections.cs)
also check Unicode text, invalid positions, library edits and failure order.
