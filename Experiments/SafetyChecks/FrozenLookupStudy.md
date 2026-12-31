# Frozen FastId lookup evidence

`FrozenLookupStudy.Run()` compiles the [actual decoder](../../examples/fastid/frozen/Alphabet.gv), [encoding alphabet](../../examples/fastid/dictionary/Encoding.gv) and [frozen dictionary](../../examples/collections/FrozenDictionary.gv). The study reads back the retained package for `Incursa.FastDigits.Digit`. It checks one compiled lookup against an independent alphabet and alias rule. It supplies no assumptions to a caller or runner.

## Symbolic coverage

The 43 codes from U+0030 through U+005A are singleton inputs. The other three intervals are U+0000–002F, U+005B–D7FF and U+E000–10FFFF. The study checks that they cover every Unicode scalar exactly once. Surrogates are outside the declared `char` type. The expected result is uniformly −1 on each outer interval because all alphabet symbols and aliases lie in the singleton window.

On this small graph each demanded slot has a value valid throughout its input part. Parameters share the caller's suspended cell. Records defer their fields. Every guard and selection must have an exact decision. The four comparison operations including `AtMost` accept disjoint intervals or equal points. A comparison that could distinguish values inside a part stops the proof. Converting a Unicode scalar to its integer code preserves the interval. Subtraction requires exact operands and checked arithmetic.

A completed part demands exactly one count of the actual offsets literal. A get must use a point address and the checked integer codec. The study checks the offset address against the normalized character, the one-based position against the expected row and the second get against the actual value literal. A demanded loop, key literal, unsupported operation or uncertain result discards the entire cover. Thus a complete cover establishes no sparse traversal on any input of this particular entry.

| Input class | Unicode scalars | Count | Offset get | Value get | Checked logical bytes per call |
| --- | ---: | ---: | ---: | ---: | ---: |
| Outside the window | 1,112,021 | 1 | 0 | 0 | 432 |
| Gap in the window | 8 | 1 | 1 | 0 | 648 |
| Hit, including three aliases | 35 | 1 | 1 | 1 | 992 |

The byte column gives the predicted checked meter debit, including first use of each literal. The offset and value columns occupy 216 and 172 bytes respectively. Every integer count or get charges its full column length even though validation needs only the header and exact extent before decoding an addressed word.

## Replay and controls

The proof covers 1,112,064 inputs in 46 parts. Separate checked and prepared executions sample 132 inputs, including both ends of each part, ASCII and U+1F686. Both modes allow zero visits and must produce no iteration event. The checked mode also compares the logical byte debit in the table.

* Selecting the sparse branch with the same 43-slot index prevents proof. The checked runner refuses a zero-visit budget on `Z` and uses 32 visits with sufficient budget.
* Making U+1F686 an alias changes the interior of one broad interval while preserving its endpoints. The comparison becomes unresolved.
* Trailing data, a wrong positive row and a negative gap sentinel all prevent proof. The negative sentinel still returns −1 for the tested gap, so output comparison alone would miss it.
* Replacing only the unused key literal with malformed bytes leaves the lookup cover unchanged. This says nothing about operations that inspect those keys.

The study admits up to eight verified bodies of 69 slots each, six active call levels and five inputs per activity. A dormant `Iterate` may have seven inputs. A demanded scan or hash probe prevents proof. Reversing the bounds comparison forces the probe with the same stored columns and fails under a zero visit limit. It requires a closed pure graph with one result per body and no predecessor work. Analysis has 50,000 logical work units and 1 MiB for literal copies and codec charges. Compilation, ordinary package verification and the separate replay controls are outside that allowance. Exhaustion releases no partial result. The conclusion concerns the folded lookup only. It does not establish correctness of the builder for other alphabets or of arbitrary dictionary snapshots.
