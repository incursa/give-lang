# Names, letters and bytes

Start with [GuestList.gv](GuestList.gv). Someone has pasted a list from two different systems. A name can appear more than once. Some rows contain only spaces. We need one sorted list for the invitation printer.

Run these commands at the checkout root with .NET 10. Use `printf` so the shell supplies the exact line endings in the example.

```sh
app=examples/learn/GuestList.gv
printf '  Mae \rAda\nLin\r\nAda\r' | ./give run "$app" -
./give test "$app"
./give inspect "$app"
```

The result is `"Ada\nLin\nMae"`. The quotes and escapes show how the CLI represents the returned string in JSON. The program has no permission to print a line. Another caller could take the returned string and send it somewhere else.

To write the same program without a Give compiler, open [GuestList.gasm](GuestList.gasm). The [model exercise](../../Experiments/ModelLanguage/Owned.md) compares a hand-authored listing, an independent Python file and this program, then changes the order of trimming and filtering.

## Follow a value through two functions

```gv
public string main(string raw) {
    var guests = Clean(SplitLines(raw));
    return JoinLines(Sort(Distinct(guests)));
}

lines Clean(lines names) {
    return NonEmpty(TrimLines(names));
}
```

`SplitLines` accepts CR, LF and CRLF. `Clean` trims the whitespace around each name, then drops empty names. `Distinct` keeps the first occurrence of each exact name. `Sort` compares UTF-16 units in ordinal order. `JoinLines` inserts one LF between names. No culture or spelling normalization is implied. `Ada` and `ada` are different here. So are a single `é` and an `e` followed by a combining accent.

The shared [text operations](../../Experiments/Runtime/Library.cs) spell out the whitespace set and the 65,536 line limit. For example, trimming removes a nonbreaking space (U+00A0) and preserves a next-line character (U+0085). The [saved cases](GuestList.gv.tests.json) include both.

**Try these edits in the Give 101 workspace.**

1. Put the cursor on `Clean` in `main`. Hover should show `lines Clean(lines names)`. Press F12 to reach its definition. Move the definition above `main` and rerun the tests.
2. In the helper, change `NonEmpty(TrimLines(names))` to `TrimLines(NonEmpty(names))`. Try `printf '   \nAda' | ./give run "$app" -`. The result is now `"\nAda"`. The row of spaces survived the filter and became empty later. Restore the original order.
3. Replace `Clean(SplitLines(raw))` with `Clean(raw)`. The editor and `./give check "$app"` report `MS5108` at `raw`. The function needs `lines`. The model name for the supplied `string` is `text`. Undo and save.

Inspection shows seven value-producing steps. The scalar plan expands the helper. A [retained package](../../Experiments/Computation/ApplicationBoundaries.md) keeps the helper as a private body. Both ways of calling it require the result of trimming before filtering. [The library checks](../../Experiments/LanguageBreadth/GuestListChecks.cs) move the helper across files, publish an operation over it, and verify that a separate consumer can call only the public operation.

## Name a message once

Open [Words.gv](Words.gv). In a copy, declare `private const string Prefix = "Hi, ";` after the import and change the write to `Console.WriteLine(Prefix + "💡!");`. Run it again. The output is unchanged. Use **Go to Definition** on `Prefix` to find where the message starts.

Try replacing the bulb with `\uD83D\uDCA1` inside the quotes. The source gets longer. The value still contains one bulb. An incomplete pair is an error. Give preserves the characters you supplied, including combining marks. The [model example](../../Experiments/ModelLanguage/Text.md) also lets you edit the message without recompiling a source file.

## How long is a name?

[TextSize.gv](TextSize.gv) returns one record with three counts.

```sh
printf '🎸' | ./give run examples/learn/TextSize.gv -
./give test examples/learn/TextSize.gv
```

| Input | `Length` in UTF-16 units | `CodePointCount` in Unicode scalars | `ByteCount(Utf8(...))` in bytes |
| --- | ---: | ---: | ---: |
| `A` | 1 | 1 | 1 |
| `é` | 1 | 1 | 2 |
| `e` followed by U+0301 | 2 | 2 | 3 |
| `🎸` | 2 | 1 | 4 |
| `👩‍💻` | 5 | 3 | 11 |

A user may see one symbol made of several scalars. None of these functions counts grapheme clusters. Use byte counts when a protocol sets a byte limit. Use scalar positions when calling `CodePointAt`.

## Find the last scalar

[LastScalar.gv](LastScalar.gv) returns the empty string for empty input. Otherwise it reads the last scalar by its zero-based position and converts its number back to text.

```sh
last=examples/learn/LastScalar.gv
printf 'A🎸' | ./give run "$last" -
printf '' | ./give inspect "$last" -
./give test "$last"
```

The first call returns the guitar. The second selects the empty result. Look for `unused in this execution` on `CodePointAt`. The invalid position −1 never causes a read.

Replace `CodePointCount(message)` with `Length(message)`. Both have type `int` and the program still works on `A`. Try `printf 'A🎸' | ./give inspect "$last" -`. The length is three units. Position two is past the last of two scalars. The first fault is `Bounds` at `CodePointAt`. Restore the count. If you instead pass `Utf8(message)` to `CodePointAt`, type checking rejects the byte array before the program runs.

The [independent JavaScript check](../../Experiments/DeveloperPreview/text.cjs) reads only the three plans and their saved cases. It also compares each program on 3,375 short inputs with and without derived numeric proofs.

```sh
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/give-text.XXXXXX")
for name in GuestList TextSize LastScalar; do
    ./give plan "examples/learn/$name.gv" > "$d/$name.json"
done
node Experiments/DeveloperPreview/text.cjs "$d"
```
