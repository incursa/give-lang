# Ordinal substring search

Add [Substring.gv](Substring.gv) alongside [Ordinal.gv](Ordinal.gv) and
[Fields.gv](Fields.gv) when packing Give.Text with the pinned Give.Characters
dependency. This produces a new Give.Text pin. Existing callers can still build
the original two-source module unchanged.

| Function | Result |
| --- | --- |
| `IndexOfFrom(text, needle, start)` | First absolute scalar index at or after start, or −1. Empty needle returns start. An offset outside 0 through CodePointCount(text) fails with Contract, including on empty searches. |
| `ContainsText(text, needle)` | True if the needle occurs anywhere. An empty needle always occurs. |
| `LastIndexOf(text, needle)` | Greatest matching scalar index, or −1. Overlapping matches count. Empty needle returns CodePointCount(text). |

Both strings are runtime inputs. Positions count Unicode scalars, starting at
zero. Matching preserves case, combining marks and embedded NUL. For example,
`IndexOfFrom("🎸ababa", "aba", 2)` returns 3. The earlier match at 1 lies
before the offset. The precomposed letter é differs from e followed by U+0301.

[Find.gv](checks/Find.gv) accepts a single owned query and returns an integer
via scalar linking. [SearchText.gv](checks/SearchText.gv) exposes all three
functions as separate retained entries. [Expansion.gv](checks/Expansion.gv)
combines all three searches in one `Matches` record. [NestedFind.gv](checks/NestedFind.gv)
also carries the request tag into the reply. Both fit in scalar plans.
[SearchPair.gv](checks/SearchPair.gv) runs two queries on one text.
Its combined searches exceed the 256-node limit for a single body.
The compiler retains the helpers and publishes both results through a
[v2 transform](../../ScaleChecks/README.md#record-inputs-and-results).

For example, the input below returns a first index of 3, presence of true
and a last index of 3. Only the first search uses `start`. An invalid
offset fails the whole request before it publishes any fields.

```json
{"type":"Query","fields":{"text":"🎸ababa","needle":"aba","start":"2"}}
```

For a one-scalar needle, forward searches use Give.Characters and
`LastIndexOf` scans the text once, keeping the last matching scalar index.
These searches work even when encoding the text would exceed the byte limit.

For longer needles, all three functions compare scalars directly.
`IndexOfFrom` checks the offset before searching and starts there without
copying the suffix. The host's iteration quota covers explicit loop visits.

A second start inside a matched prefix must repeat that prefix over the
overlap. If the prefix contains at least three copies of its shortest
repeating block, the search advances by one block and keeps the overlap.
Otherwise it can skip more than a third of the prefix. Keeping at least
two full blocks lets the next comparison resume at the first unseen scalar.
If an extension breaks the repeat, no shift of one block or less can still
match. Such a shift would repeat the entire block and require the next
scalar to agree too. The search keeps a fixed number of counters and uses
no encoded copy or table of offsets.

Run these commands from the repository root with .NET 10 and Python 3.9+.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/ScalarText/substring_check.py
dotnet build Experiments/RecordRunner -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/ScalarText/expansion_check.py
python3 -B Experiments/TypesBcl/ScalarText/units_check.py
```

The checks compare Python's find, rfind and containment against checked and
ordinary execution. They verify byte-identical source and pinned packages,
the character dependency pin, refusal of an incorrect digest, and a scalar
link for each operation. Empty searches, invalid offsets and repeated
prefixes also run under explicit iteration budgets.

The record and unit checks pack the [original search source](checks/original/Substring.gv)
against its historical module pin. They check the original `Find.main` plan
digest and verify that adding a UTF-16 length helper leaves its bytes unchanged.
They also pack the current source, reject the old pin, check that linking
twice gives identical bytes and compare source and pinned packages.
Keep the fixture unchanged when updating the library.
