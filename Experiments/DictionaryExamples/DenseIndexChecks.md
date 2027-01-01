# Frozen dictionary index evidence

`DenseIndexChecks.Run()` checks the [source template](../../examples/collections/FrozenDictionary.gv) and its sealed module through the compiler. It compares the two executable packages byte for byte and reads the package back before running it. The study installs no proof and changes no input domain.

## Signed bounds

A nonempty, validated key column gives a minimum and a maximum. For an ordered same-sign pair the difference is between zero and 2,147,483,647. The mixed-sign path reaches subtraction only for a lower bound of at least −255 and an upper bound of at most 255. Thus its difference is at most 510. The format bounds the item count by 2²⁰. Doubling that count is safe. The dense path checks the difference before adding one, so its width is at most 256 and at most twice the count.

The retained interval proof checks these arithmetic obligations independently. Seven fixed windows cover signed endpoints, a mixed-sign interval and the width limit. Each query includes every signed 32-bit key. Removing the guards produces checked overflow witnesses for subtraction, span plus one and corrupt one-based offsets. The checks compare the exact introducing slot and failure kind on the arithmetic projections.

For four compiled integer dictionaries, including a singleton at the signed minimum, the study also projects the emitted address calculation, preserving the signed guards and slot numbers. From the validated constant it substitutes the exact endpoints and offset count. It checks how the record fields are used before replacing the unused scaffolding. A completion edge asks whether the subtraction runs. The resulting full-domain cover must skip it outside the window and give an in-range difference throughout the window. This proves the guarded address for those snapshots. It does not prove the builder loops or arbitrary record programs.

## Literal and demand controls

The independent fixture check bounds itself to 256 keys, 1,024 logical debits and 2 MiB of column data. It validates integer or character keys, integer values, and integer offsets through the checked codec. The lengths must agree. Every positive position must name a distinct existing row whose key has exactly that address. Every row must appear once. Zero therefore denotes a gap. Subtracting one maps it to −1 and maps hits to valid insertion-order positions. Values can themselves equal zero or −1.

A well-encoded offset array can still assign a gap to a real row. A deliberately edited package demonstrates this false hit and fails the independent check. The check is confined to test fixtures. It cannot justify inferring a contract for arbitrary incoming bytes or inspecting dormant payloads during execution.

The unmodified checked and prepared runners exercise dense hits, holes, outside misses, an empty table, a seven-key scan, eight colliding keys starting in slot 16 of 17, a ninth-probe miss, supplementary characters and snapshot changes. A zero iteration allowance on the dense path excludes key-loop visits. The checked data meter distinguishes a count, an offset get and a value get, including the first use of each literal. Each integer count or get charges the full column length. The codec validates the header and exact byte extent, then decodes just the selected word for a get. Every integer bit pattern is legal. The character column still needs full validation when demanded.

A hit leaves a failing fallback dormant. The dense path ignores a damaged key column. A miss leaves damaged values untouched. A bad offset encoding fails even for an outside miss because count precedes the range guard. An earlier rejected requirement prevents all three reads. Additional edits distinguish a bad encoding, a valid but oversized row position and subtraction overflow. These whole-entry controls check the observed result or failure kind. The ordinary entry failure-path API does not certify record and column sites.
