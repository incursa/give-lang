# Checked operator trial

A library can declare what addition means for a price. The trial uses ordinary Give v3 projects and requires an explicit declaration. The spelling and numeric scope are provisional.

```gv
record Cents {
    int units;
    public static Cents operator +(Cents left, Cents right) {
        return Cents(left.units + right.units);
    }
}
```

Run [Penny.gv](../../examples/learn/Penny.gv). Its second operator divides by an `int` and rounds to the nearest cent, choosing the even cent at a tie. The function returns the difference between pooling two prices before division and dividing them separately.

```sh
./give test examples/learn/Penny.gv
printf 1 | ./give run examples/learn/Penny.gv -
printf 3 | ./give run examples/learn/Penny.gv -
```

| Price in cents | Two rounded halves | Rounded half of total | Returned difference |
| ---: | ---: | ---: | ---: |
| 1 | 0 + 0 | 1 | 1 |
| 2 | 1 + 1 | 2 | 0 |
| 3 | 2 + 2 | 3 | −1 |
| −3 | −2 + −2 | −3 | 1 |

Rounding belongs to this library. Ordinary `int / int` retains its existing quotient. At 1,073,741,824 cents, adding the two prices overflows even though the mathematical quotient would fit. Regrouping can change an answer or hide a required failure.

## Choosing an implementation

- Declare `public static Result operator +(Left a, Right b)` or `public static Result operator /(Left a, int b)` inside a record. `operator checked +` and `operator checked /` are equivalent explicit spellings. The containing record supplies the result and at least one operand. Its own visibility limits access. A declaration is a typed body with ordinary [contracts](../DeveloperPreview/Language.md#demand-failure-and-completion).
- The prototype uses concrete records with exactly one `int` or `long` field. Addition takes two such operands. A mixed sum needs an exact ordered declaration. Division takes a quantity and an `int` divisor. Neither argument reversal nor implicit widening selects an operator. The glyph has its usual precedence. Each owner may declare it once.
- A declaration named `Add`, `Plus` or even `op_Addition` grants no syntax. A non-operator with the same argument types remains an ordinary method. Two candidates for one ordered pair are ambiguous regardless of source order or expected result. A call can use an explicit operator only when the owning record is visible. An import cannot manufacture a new meaning for two unrelated types.
- Only a pure body is eligible. The compiler rejects a host read even through a helper. `serial` cannot enter an operation body. Checked arithmetic preserves the existing failure rules and source grouping. The checker verifies a signature and its stated conditions. It does not prove that a provider implements a mathematical law. Wrapping declarations, custom equality, Boolean control and additional glyphs are outside this trial.

| Diagnostic | Try this edit |
| --- | --- |
| `MS5108` | Use `price + 1`. The message gives the ordered operand types. |
| `GV2050` | Change `operator +` to `operator unchecked +` or `operator &&`. |
| `GV2051` | Change `Cents right` to `int right` in the sum or add a second field to the carrier. |
| `GV2052` | Declare the same mixed signature in both participating types. |
| `GV2053` | Request `--rebuild-original` for a source with an explicit operator. |

## Demanding two operands

[The unmarked controls](OperatorChecks.cs) still distinguish a lazy named call, an ordinary operation and an interface implementation. [The new checks](ArithmeticChecks.cs) replace a sum body by `return left;`, a constant, or a local call. For every provider, requesting `(Cents(3) + Cents(n+1)).units` at `int.MaxValue` raises overflow. An unused result can leave that addition dormant. A skipped branch demands neither operand. Independent ordered obligations still run on a selected path.

The [binder](../../Compiler/DataCompiler.Operators.cs) observes the payload of each operand in the same entering scope. Both observations gate the body and the returned value. Neither observation is a predecessor of the other. Using the same producer twice shares its value. Two occurrences of a read each run once when needed. Reading `a.due + b.due` can leave `a.notes` and `b.notes` dormant. Validators and preconditions still apply.

A single scalar field makes the arithmetic payload unambiguous. Giving every field of an invoice that role would force unrelated work. Choosing one by name or by analyzing the current implementation would make the contract unstable. For a richer domain type, keep a quantity in a field or use a named operation. A declaration of which projections participate, generic operator constraints, additional result types and a broader conversion policy remain open.

## Inspect, rebuild and edit

```sh
d=$(mktemp -d)
./give package examples/learn/Penny.gv > "$d/prices.json"
./give model owned "$d/prices.json" "$d/prices.gasm"
./give model owned "$d/prices.gasm" "$d/prices.gmb"
./give model owned "$d/prices.gmb" "$d/back.json"
```

The [owned model](../ModelLanguage/README.md) uses two private definitions and ordinary field, copy, prerequisite and checked arithmetic instructions. Look for `Penny.Cents.op_Addition`. Its two input projections have no ordering edge between them. The body begins after both. Only `Penny.main` is an entry. The scalar path can expand the same calls. A scoped source module includes the declaration in its pinned interface and retains the original source. The [bundle](../DeveloperPreview/README.md) uses `give.bundle.v9` for the declaration even when the executable can omit it. Existing plans and earlier archives keep their schemas.

In VS Code hover over the last `+` or `/` in [Penny](../../examples/learn/Penny.gv). Go to Definition selects the glyph in its checked declaration. The integer addition inside the body has no record implementation. [Three-file checks](../Editor/tests/operators.cjs) move a declaration without changing its signature, remove permission, repair it and follow the current symbol again.

```sh
dotnet run -c Release --project Experiments/ExpressionChecks
for project in Library RecordRunner RequestHost ModelLanguage/Tool
do
    dotnet build "Experiments/$project" -c Release
done
python3 -B Experiments/ExpressionChecks/arithmetic.py
sh Experiments/Editor/build.sh
sh Experiments/Editor/tests/preview.sh
```

[The independent check](arithmetic.py) uses rational arithmetic and exact rounding on 2,555 requests per mode, including zero divisors, negative denominators and signed endpoints. It also verifies canonical package bytes, independent operand gates, [JS results](arithmetic.cjs), old source rejection and mislabeled archives. The last command needs a local VS Code desktop and uses a disposable profile.
