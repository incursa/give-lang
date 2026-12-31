# Keep a collection across an edit

Run the checks from the repository root with a .NET SDK that targets .NET 10.

```sh
dotnet build Experiments/CollectionContracts/Composition -c Release -m:1
dotnet Experiments/CollectionContracts/Composition/bin/Release/net10.0/CollectionComposition.dll
```

To run one group, add `--filter snapshots`, `--filter types`,
`--filter ledger` or `--filter frontend` to the second command.

The callers import ordinary Give libraries. The [library guide](../../DeveloperPreview/Libraries.md#collections)
lists the public operations. [Snapshots.gv](Snapshots.gv) covers appending a list
to itself, copying from a saved batch after reset and updating one row of a
matrix while another row still holds the same original list. Its `Recount`
example replaces one count inside a bin, keeps the bin number and passes
both versions through a buffer of records.

The checks compare models from source and pinned libraries, then reopen
them for checked and prepared execution. The integer examples also run
as in-memory CIL before and after specialization. A recording of `Refill`
checks that two writes fill vacant positions before the next append.
The ledger and frontend run on the checked and prepared paths.

## Inspect a token edit

[TokenHistory.gv](TokenHistory.gv) calls [the scanner and assembler](../../SelfHosting/Assemble.gv)
and passes the selected revision to [the parser](../../SelfHosting/Parser.gv).
The token stack keeps both versions of the edited token. Position zero on the
stack selects the replacement. Position one selects the original.

For `int main(){return 1 + 2;}`, copy token 9, the semicolon, over token 8,
the number 2. The parser reports a missing operand at token 8. The location
comes from the semicolon at position 23. Selecting the previous version
gives the same tree as parsing the unedited program.

The name index in the same file records every identifier occurrence in a
`List<int>`. The spellings `Aa` and `BB` have the same routing code in
[the index](../../../examples/collections/IndexedDictionary.gv). Comparing
the full key keeps their positions separate. Looking up an unknown name
gives `Contract`. Asking for a position beyond a known name's list gives
`Bounds`.

## Correct a ledger

[Ledger.gv](Ledger.gv) accepts a request with batches of postings and a
list of corrections for one account. Batches can arrive in any order.
Each account keeps its first position, even if its first batch was empty.
Corrections use zero-based positions in the combined list for that account.

```give
var row = OpenName<List<Posting>>(book, request.account);
var revised = SetEntry(row, Correct(EntryValue(row), request.edits));
return Audit(Statements(book), Statements(revised));
```

Each replacement constructs a posting with the original number and the
new amount. The [serial block](../../DeveloperPreview/Language.md#when-a-later-visit-replaces-a-value)
requires every edit to succeed, even when a later edit replaces the same
position. For two postings of 25 cents, changing the first to −5 cents
leaves the old balance at 50 cents and gives a revised balance of 20 cents.
The returned audit contains both sets of entries, including the untouched
accounts.

[LedgerChecks.cs](LedgerChecks.cs) compares every posting and balance with
an independent calculation. It also changes a returned array and checks
the input, other statements and a later request for accidental sharing.
Posting numbers must be positive. An invalid number, a missing account,
an invalid edit position or an overflowing balance prevents publication
of the whole audit.
