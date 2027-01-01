# What does a member have to read?

The [first example](First.gv) intentionally stores a division by zero in a spare field. Run it with the .NET 10 SDK from the checkout root.

```sh
printf 1 | ./give run examples/receivers/First.gv -
./give test examples/receivers/First.gv
./give test examples/receivers/Checked.gv
```

The first command returns `"1"`. Change only the return expression in `First.gv` and run again. Restore `First(pair)` to run the saved tests.

| Expression | Give v3 when `n = 1` | Proposed receiver rule |
| --- | --- | --- |
| `pair.first` | 1 | 1 |
| `First(pair)` | 1 | 1 |
| `pair.Get()` | Division by zero | 1 |
| `pair.Tag()` | Division by zero | 7 |

For `n = 0` the mandatory validator fails in all four cases. Replace `first > 0` with `spare > 0` and even a direct field read must face the division by zero.

## Try the proposed behavior explicitly

[Checked.gv](Checked.gv) uses ordinary private helpers to separate the check from the other value. It validates the old receiver, builds a replacement and uses both. Input `1` produces `"9"`. Replacing `8` by `0` fails the new check. Returning `Tag(pair)` gives `"7"` for a valid receiver and still fails the old check for zero. Changing `main` to `public serial int main` requires complete values and exposes the faulty field.

This example encodes the behavior in one closed program. A record field named `valid` has no special meaning or authority. A public abstraction must enforce construction and validation at its own boundary. [The design review](../../Experiments/Computation/LanguageCoverage.md#receiver-validity-and-updates) explains why an ordinary whole-value completion edge cannot express the intended policy.

[The source checks](../../Experiments/LanguageChecks/ReceiverDemandChecks.cs) exercise both examples as scalar and retained programs. [The direct model](../../Experiments/EntryChecks/ReceiverChecks.cs) uses a host read that can fail in place of the spare division. It also checks ordered completion, conditional publication, a changed validator and separate invocation state.

```sh
dotnet run -c Release --project Experiments/LanguageChecks
dotnet run -c Release --project Experiments/EntryChecks
```
