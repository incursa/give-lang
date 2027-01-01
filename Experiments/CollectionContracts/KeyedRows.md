# Read a change log by position or by key

[KeyedRows.gv](KeyedRows.gv) stores integer keys and generic payloads in insertion order.
[BayLabels.gv](BayLabels.gv) imports it to look up a bay's current label and inspect
its history. The first change sets bay 8 to `north`. The third sets it to `south`.
A later blank label for bay 0 clears its display.

| Call in Bays | Result | Loop visits |
| --- | --- | ---: |
| `Read(0, true, false, "unknown")` | `"8=north"` | 0 |
| `Read(8, false, false, "unknown")` | `"south"` | 5 |
| `Read(0, false, false, "unknown")` | `""` | 5 |
| `Read(9, false, false, "unknown")` | `"unknown"` | 5 |
| `Read(8, false, true, "unknown")` | `"unknown"` | 0 |

Start with `EmptyRows<T>()` and append each complete `Entry<T>` using `AppendRow<T>`.
`ItemAt<T>` takes a zero-based position and returns a supplied fallback entry for
negative or past-end positions. `LastByKey<T>` visits every row once, including
duplicates, and returns the last matching value or the caller's fallback.
It carries a position and the current selection through one guarded loop.
A value equal to the fallback is indistinguishable from a miss through this API.

The columns are public. `Aligned<T>` checks equal counts. If a caller constructs
unequal columns directly, both reads return their fallback. Give only demands
the loop result on the aligned branch, so malformed inputs cost zero visits.
Appending a pair preserves any existing length difference.

Build Experiments/Library and Experiments/RequestHost in Release. Run
`python3 -B Experiments/CollectionContracts/keyed.py` from the repository root.
The script stages temporary project files, compares source and pinned package
bytes, and checks retained and linked execution with checked and worker hosts.
It checks exact visit limits, one fewer visit where applicable, and rejection
of helpers that interchange the fixed key type and an arbitrary payload type.
