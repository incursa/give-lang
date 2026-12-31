# Handle a closed set of alternatives

A token can be a name, an integer, a plus sign or the end of input. Each
case carries just the values it needs. Declare those cases together.

```give
public union Kind {
    Name(string text);
    Integer(int value);
    Plus();
    End();
}
```

Use `Kind.Integer(26)` or `Kind.Plus()` to create a value. A switch
produces one value. The compiler checks every arm and requires each
alternative exactly once.

```give
var value = token.kind switch {
    Name(text) => Length(text),
    Integer(n) => n,
    Plus() => 0,
    End() => 0
};
```

The value in `n` is available only inside `Integer(n)`. Another arm may
reuse the name. A missing case gives `GV2136` on `switch` and names the
case. Access by case number, a catch-all arm and direct payload fields
are unavailable. A type with only empty alternatives can replace a series
of integer or text labels.

## Run the three programs together

[Lexemes.gv](Lexemes.gv) constructs four example tokens. Each has its
own collection of leading trivia. [Reader.gv](Reader.gv) totals the
width of a name and the value of an integer. It can also replace the
integer with the name `updated`, keeping all of that token's trivia.
[Analyze.gv](Analyze.gv) subtracts the second total from the first.
The program passes a `Stream` between Give functions. All the tokens,
their alternatives and their nested collections stay in memory.

Run these commands from the development checkout with the .NET 10 SDK.

```sh
src=Experiments/ArrayChecks/alternatives
./give inspect --component Lexemes.Sample "$src/Lexemes.gv"
./give test --component Analyze.main --source "$src/Lexemes.gv" --source "$src/Reader.gv" "$src/Analyze.gv"
printf '"26"\n' | ./give run --component Analyze.main --source "$src/Lexemes.gv" --source "$src/Reader.gv" "$src/Analyze.gv" -
```

The inspector lists the four cases and their fields. All eight saved
cases should pass in both modes. For 26 the original total is 27.
The changed total is 8. Expect `"19"`. The CLI quotes integers so it can
also represent 64-bit values exactly.

## Pin both libraries

Keep the same value and consumer, then pack the producer and reader
independently. The reader depends on the producer's exact digest.

```sh
work=$(mktemp -d)
./give pack Lexemes "$src/Lexemes.gv" > "$work/lexemes.json"
lex=$(shasum -a 256 "$work/lexemes.json" | cut -d' ' -f1)
./give pack --module "$work/lexemes.json" "$lex" Reader "$src/Reader.gv" > "$work/reader.json"
reader=$(shasum -a 256 "$work/reader.json" | cut -d' ' -f1)
./give test --component Analyze.main --module "$work/reader.json" "$reader" --module "$work/lexemes.json" "$lex" "$src/Analyze.gv"
```

All eight results should agree. The two JSON module files hold source and
verified signatures. No invocation uses them to exchange intermediate data.

To see the compatibility check, edit a private copy of the producer and
add a fifth alternative. Rechecking the existing reader should fail.

```sh
cp "$src/Lexemes.gv.json" "$work/"
sed 's/End();/End(); Unknown();/' "$src/Lexemes.gv" > "$work/Lexemes.gv"
./give test --component Analyze.main --source "$work/Lexemes.gv" --source "$src/Reader.gv" "$src/Analyze.gv"
```

The diagnostic names `Unknown`. Suppose an unknown token contributes
zero. Add an arm to a private copy of the reader and run the same tests.

```sh
cp "$src/Reader.gv.json" "$work/"
sed 's/End() => 0/End() => 0, Unknown() => 0/' "$src/Reader.gv" > "$work/Reader.gv"
./give test --component Analyze.main --source "$work/Lexemes.gv" --source "$work/Reader.gv" "$src/Analyze.gv"
```

All eight tests should pass again. A change to the producer also requires
repacking its dependent reader. The old pair
still works together.

## Demand and data ownership

The switch needs the tag, then the selected expression. Reading its tag
alone does not evaluate an unused payload. A failed producer or
precondition still fails the switch. Completing a whole value at a
`serial` statement boundary or returning it to a host can demand the
payload. A switch on a single alternative still checks its producer.

The [typed .NET example](../TypedAlternatives.cs) uses
`GivePackage.BindComponent`, a CLR record containing `PublishedCase`
and an array of trivia records. A case carries the declared type name,
the case name and a dictionary of that case's public fields. The same
value at the CLI boundary looks like this.

```json
{"type":"Lexemes.Kind","case":"Integer","fields":{"value":"26"}}
```

Passing an ordinal, a field of a different case, the wrong owner or an
inexact field name fails before execution. A component returns a
detached snapshot. [The component guide](../Components.md) covers
execution limits, checked results and validation.

## Current scope

- A union has 1 to 32 alternatives with up to 31 payload fields
  in total. It can be a field of a record, an array element or an
  argument to a closed generic helper. The
  [assembly example](../../../examples/collections/assembly/README.md)
  uses validated records as references to earlier rows. Payloads can
  include other closed unions and owned arrays.
  [Parcel deliveries](../parcels/README.md) put a different number of
  packages inside each pickup. Cyclic layouts and generic union
  declarations remain outside this form.
- Each plan uses a fixed private product with a tag and enough storage for
  all cases. Unused positions contain total constants. Storage grows with
  the sum of the declared fields. A shape cannot project those positions.
- [CapacityStatus.gv](../../NumericHost/examples/CapacityStatus.gv) is a
  scalar example for checked, JIT and Wasm execution. A standalone
  entry cannot accept or publish the private product as a host record.
  Select a typed component to pass a union directly.
- The development language server supplies case definitions, signature
  help, completion after the type name and scoped arm variables. The
  language server checks include editable and pinned library owners.
  Installed extensions and older kits require a separate update.
- These examples exercise the language. They leave lexer implementation,
  parser recovery and adoption in the self-hosted frontend to that project.
