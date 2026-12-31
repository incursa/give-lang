# Station readings

[Readings.gv](Readings.gv) keeps an ordered journal with integer station IDs
and generic measurements. Only the owner can construct the columns or read
them directly. `Start<T>()` creates two empty columns. `Log<T>` appends one
station and one measurement. `CorrectAt<T>` replaces only the measurement
at a zero-based index. An invalid correction fails with `Bounds` when demanded.

`Latest<T>` scans once and returns the last match. `Found<T>` reports whether
the match has a positive sequence number. Sequence numbers start at one.
A miss has sequence zero and the caller's fallback value. Compare the
following calls in [StationBoard.gv](StationBoard.gv).

| Call | Result | Loop visits |
| --- | --- | ---: |
| `Temperature(4, 2, 0, false)` | `"#3 0 C"` | 3 |
| `Temperature(5, 2, 0, false)` | `"missing"` | 3 |
| `Temperature(4, 3, 0, false)` | `Bounds` | 0 |
| `Temperature(4, 3, 0, true)` | `"missing"` | 0 |
| `Advisory(-1, 4, "wind")` | `"#2 []"` | 3 |
| `Advisory(5, 4, "wind")` | `"missing"` | 3 |

The empty-board path skips the correction. A stored zero or empty message
still has a sequence number. The lookup result is public data. A caller
can construct its own result, so a positive sequence alone cannot certify
that the measurement came from this journal.

Build Experiments/Library and Experiments/RequestHost in Release, then run
`python3 -B Experiments/CollectionContracts/readings.py`. The script compares
source and pinned packages, exercises retained entries and the linked scalar
program, and checks that an importing caller cannot read either column or
construct unequal columns. It creates manifests in a temporary directory.

Use `--before-privacy` only on the earlier compiler with fixed integer fields
and guarded iteration. It checks the original parse failure, then removes the
two field modifiers in a temporary copy. The same nine calls across source,
pinned package and link must compile in that public control.
