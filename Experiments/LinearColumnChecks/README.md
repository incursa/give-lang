# Growing immutable collections

Run `dotnet run --project Experiments/LinearColumnChecks -c Release`. The checks compile ordinary Give, round-trip its package and run both entry schedulers. Additional checked plans supply raw bytes to reach malformed windows and capacity boundaries without a large loop.

## Ownership

The runner derives eligibility from each revalidated step plan once. A single bytes state must flow through one append or replacement to the sole iteration result. The element may be any of the eight fixed-width integer types, `bool`, `bit` or `char`. A chain of one-field record constructions and projections is transparent only when every link has one consumer. The proof counts all incoming uses including dormant reads. Other consumers, ordering and observation operations keep ordinary execution. A single guarded append can qualify under the rule below. A separate outer capture can alias the original seed because the first successful edit detaches its result.

An eligible loop owns a private buffer in that invocation alone. The first demanded update uses the ordinary codec. A visit with a failing operand does no speculative validation. Zero visits forward the seed unchanged. Later appends extend a valid prefix and debit the same logical scan and output sizes in order. The 1 MiB ceiling bounds both capacity and count. An append buffer may have spare space and an unfinalized count while private. Normal completion or an early stop publishes an exact-length array with the final count. A fault discards the buffer. Public output still passes the ordinary publication checks.

An eligible replacement loop obtains a detached, exact-size snapshot from the first successful `OwnedColumn.Set`. Each later visit charges the checked scan, checks the index and value, then charges the output before changing one element. The header and length stay fixed. A failed index consumes just the scan. Recording, cancellation and output limits retain their existing behavior.

A private helper can perform the edit if its checked body projects a chain of single-field records, edits exactly one column and rebuilds the same chain. The index must be an `int`, and the exact item type must match the element. The runner checks the actual callee body on every link. Forwarding two copies of an argument, reading the old value to calculate the new one, or swapping equal-typed arguments disables reuse. The call still executes and consumes its usual budget. [Append](HelperTransferChecks.cs) and [replacement](HelperReplacementChecks.cs) tests use the real Series library.

The first edit scans every cell in a demanded column, including an invalid value that will be overwritten. Later writes to `bool` or `bit` store only 0 or 1. A `char` write accepts one Unicode scalar, including a supplementary character. It occupies four bytes in little-endian order. A surrogate is invalid. [Character checks](CharTransferChecks.cs) cover aliasing, observers, nested calls, cancellation and corrupt tails. The [allocation comparison](../../Benchmarks/PortableOwnership/Results.md) separates logical charges from managed allocations. [Flag checks](FlagTransferChecks.cs) exercise corruption, cancellation and quota boundaries. [Integer checks](IntegralTransferChecks.cs) cover widths, signedness and the complete 64-bit domain. See the [managed allocation comparison](../../Benchmarks/PortableTransfer/Results.md) for measurements that include invocation storage.

[Replacement checks](ReplacementChecks.cs) exercise the ordinary frozen dictionary source. With eight consecutive keys the dense fill reuses a single 76-byte column for eight replacements. The same eight updates still incur 1,216 logical data bytes for the scans and outputs alone. With eight keys spaced by 1,700 the collision probes read the old state and keep the ordinary path. A record-array length test ensures that inactive columns with failing leaf expressions stay dormant.

A debugger attached at loop entry, a cursor observer, failure evidence or a recording session disables the optimization. Any scheduler requesting operation traces must set `IterationSession.IsRecording` at entry, including nested calls and truncated traces. No plan hints, proof facts or mutable host values confer ownership.

## Keep or append

A filter may select the previous one-field record or a new record containing one append. The previous record has exactly two uses. One feeds the append and the other passes straight through the selection. The update can be a checked private helper or an explicit projection, append and reconstruction under one matching guard. Every intermediate value in the update has a single consumer. A second read, including one on a dormant path, disqualifies this shape.

An empty traversal or a traversal that skips every update leaves the seed untouched. The first demanded update still validates the full column and detaches a private snapshot. The [helper](ConditionalTransferChecks.cs), [array](GuardedArrayChecks.cs) and [fixed-width](GuardedTypedArrayChecks.cs) tests check failures, quotas and snapshots on both execution paths. A conditional replacement and a selection of bare byte buffers use ordinary execution.

## Deterministic storage control

For the Give `Make(512)` loop the original 512 int append results contain 547,840 bytes in total. The private path allocates successive capacities of 48, 96, 192, 384, 768, 1,536 and 3,072 bytes. Growth copies 3,024 bytes of prefixes. One last trim copies 2,092 bytes. The seven capacities and trim total 8,188 bytes. These counts exclude frames, scalar and header temporaries, and the first append's additional 44-byte seed snapshot when metered or cancellable. The same logical input and output debits remain mandatory. Physical column growth is linear while logical data charges still grow quadratically.

The focused test inspects private eligibility and capacity via reflection without adding a public instrumentation API. It skips the private buffer probe when a debugger is attached. This optimization needs a raw byte seed and an eligible entry loop. A seed that already has shared storage keeps that representation.

## When another value still needs the old contents

The [parcel desk](../../examples/collections/growth/README.md) retains the original
list, corrects an item, then resets and writes the next batch. The runner must
preserve each version, including when different fields are demanded later.
The same rule applies to array operations written directly in Give.

The [snapshot implementation](../Computation/Frozen/Collections/OwnedColumn.Snapshot.cs)
starts with the existing fully checked append or replacement. The result is
detached from the input. Later updates share immutable storage.

* A fixed-width column has 32 rows per page. A write copies at most one page
  of cells, up to 256 bytes. A partial last page stays outside the index.
  Appending to it copies its occupied prefix and writes one new cell.
* Text, bytes and line sequences each use one page per encoded value. Replacing
  a short string next to a large one leaves the large payload alone.
* A balanced immutable list indexes completed pages. Appending a full page,
  looking up an indexed cell or changing an indexed page costs logarithmic
  work in the number of pages. Updates share untouched subtrees. Counting and
  addressing the last partial page take constant work. Reading and writing
  variable-size values also cost work proportional to their payload.
* Reconstructing the entire `GIVECOL1` column costs linear work. A byte view
  can reuse its private encoding. Publishing bytes returns a detached copy.
  The public byte-array codec still validates raw input at each invocation.

Logical debits, errors, visits and wire formats stay the same. The 1 MiB cap
includes the header. A checked build with a data quota can still refuse a long
append loop because every logical scan and result counts. A reset or pop can
retain cells up to the high-water mark. A fresh empty value can release its
reference to them. Other snapshots may still keep them alive.

[SnapshotChecks.cs](SnapshotChecks.cs) compares all 14 scalar types with the
original codec, including changed widths, old and new branches in one result,
truncated input, raw byte offsets, wrong types, quota boundaries and detached
publication. [GrowthChecks.cs](GrowthChecks.cs) checks source and pinned
libraries, reloading, specialization, checked and prepared execution, and
both async paths. A recorded reset after two writes must replace two positions
at 52 bytes before growing to 56 bytes.

## Collections inside other collections

The [token example](../../examples/collections/trivia/README.md) stores a
variable number of trivia items on each token. In the managed runners a
cell in an outer bytes column can point to an immutable child column.
Appending another token can reuse that child. Replacing it on one branch
leaves the other branch intact. A typed lookup returns the same snapshot.

Only the runtime can make a trusted snapshot. The first edit still validates
and detaches the complete raw seed. Size, scan and output charges use the
logical bytes, including the length prefix and the full size of each child.
The 1 MiB limit applies even if many rows share one value. A byte observer
or publication can request a contiguous copy. The runtime writes the result
iteratively so a deep plan cannot consume the host call stack.

[SnapshotChecks](SnapshotChecks.cs) checks reference identity, raw reads,
the exact size and work limits, malformed seeds and a depth of 4,096 in the
runtime. Give source has a separate limit on collection nesting.

## Drop unused positions

[RetentionChecks](RetentionChecks.cs) keeps an old collection readable
while building a second one. Two 512 KiB text values plus framing exceed
the 1 MiB column limit. A pop or reset can leave the first value above
the logical end. A write at an earlier position can then exceed the limit.
The same write succeeds after an explicit [trim](../../examples/collections/growth/README.md#drop-unused-positions).

For a stack of 40 integers the trace describes a 204-byte column. After 38
pops, trimming visits two positions, yielding a 52-byte column. The next
push produces 56 bytes. The test also trims a stack of 4,096 records, keeps
the original version and checks that an unused failing field stays dormant.
These numbers measure the encoded contents of a column. They exclude
allocator overhead, call state and other live snapshots.

[SnapshotChecks](SnapshotChecks.cs) also counts distinct backing arrays
reachable from the live text columns. In a 256-row column the first cell
contains one ASCII character and each remaining cell contains 2,048.
Rewriting the first cell after a reset leaves 523,265 bytes reachable.
The compact one-row value holds 49 bytes. Keeping the original during
the rewrite and trim gives a peak of 523,363 bytes across the three
snapshots and leaves 523,358 after dropping the intermediate one.
This counts storage shared between snapshots once. It excludes object
headers, tree nodes, transient allocations and other live data in the process.

## In-memory CIL

[Run the parcel desk](../../examples/collections/growth/README.md#run-the-compiled-version)
with `run-columns --immutable`. [CompiledColumns](../MapExecution/CompiledColumns.cs)
takes one closed pure package with integer inputs and an integer result.
[The emitter](../MapExecution/CompiledColumns.Emit.cs) generates a CIL branch
for each supported operation. A pending operand transfers control to that
operand on an explicit work stack. Construction keeps field references.
A projection asks for one field. A completion edge settles the entire
product in declaration order. Field offsets count flattened leaves, including
the leaves of a nested record before a later field.

For a pure entry with `int` arguments and result, call `Run`. For any
combination of signed and unsigned integers of 8, 16, 32 or 64 bits,
`RunIntegers` checks each boxed argument against its declared CLR type.
It returns the matching integer type even when the answer is zero. A
boxed `int` cannot supply `uint` or `ulong`, even if its current value fits.

The experiment covers counted, byte and text loops, nested product state,
closed helper calls, branches, recovery, checked integer and bit operations
and private integer, Boolean, text, character, bit and byte columns. It admits up to 512 definitions and 8,192
operations. Compilation checks unused bodies. External operations, open
libraries, additional roots, unsupported operations and non-integer
interfaces are refused. Runtime compilation requires a JIT. The result
lives in the current process. This command produces no standalone DLL.

[CompiledColumnChecks](CompiledColumnChecks.cs) compares values and loop
events with checked execution, including `break`, `continue`, nested loops,
a record with a failing sibling, whole-record recovery and a shared failing
producer. Call and visit exhaustion, cancellation and an observer throwing
an overflow all escape recovery. A fresh call still succeeds.
[The CLI tests](../LanguageChecks/columns/check.py) include the existing
bitset compiler and this separate immutable path.

## When a lookup waits until the loop is over

[The scanner](../../examples/collections/words/Occurrences.gv) keeps a
dictionary in a loop and asks for one product count at the end. A lookup
can need the keys and leave every stored value unused. Evaluating the
whole dictionary at every update would change which failures appear.

For an eligible pure loop the [runtime](../MapExecution/LoopCheckpoints.cs)
charges the visits in their original place and records how to find the
previous state. A later request for a field opens a window of visits.
At each boundary the runtime saves requested results. With a call or
visit limit, it also saves the request order so rebuilding a paid prefix
consumes no extra logical calls or visits. Without either limit, it can
rebuild only the newly requested field from the same immutable inputs.
After a break, that work ends at the last visited row. Cancellation
remains active. Each engine uses its own evaluator for this work.

The [field replay checks](../ScalarActivationChecks/DeferredFieldReplayChecks.cs)
compare a single nested total with a request for three additional fields.
The [call checks](FirstInputChecks.cs) cover a shared helper and a second
helper used only by a later field under a call limit alone.

Counted and range loops can use this strategy with a plain, private tuple
of owned scalar fields, including numeric accumulators. If the stop is
always false, Give can charge the full visit count and wait for a field
read. When the last step only needs counters with a safe, constant
increment or no previous fields at all, it can use one frame. The
counter uses the number of prior visits. An indexed lookup in the same
step still uses the original signed position. The final update can
overflow and stays pending until a consumer asks for it. A range that
cannot use this summary keeps its earlier windows available.

The [counted prefix checks](../ScalarActivationChecks/CountedPrefixChecks.cs)
compare signed positions, decrements and overflow against observed visits.
Run them with
`dotnet run --project Experiments/ScalarActivationChecks -c Release -- --saved-fields`.

A computed stop still runs on every visit, in order. It can read prior
fields, demand captures and run inner loops. A `break` omits all later
visits. The execution keeps up to four recent windows across the whole
call. A literal inner count helps size the outer window. For a variable
bound or a step containing another traversal, the first window holds one
row. A stop test by itself says nothing about the cost of fields read
after a `break`. Once a consumer asks for a field, the runtime can group
up to 16 rows while the cost of nested work is unknown. This avoids
storing and replaying every row separately when many nodes have no
children. After an inner visit, the estimate uses the visits charged to
this invocation. A later field that skips that work leaves the estimate
alone. Growth is limited to twice the sampled row count. The runtime
never evaluates a bound to size a window or changes the range of a
pending request.

The [sparse child checks](../ScalarActivationChecks/SparseChildChecks.cs)
read positions before child counts. They check that cheap fields can
share a window and sample live memory when the next field traverses
128 children per row. Run them with `--saved-fields`.

An older window can repeat pure calculations when a different field is
requested. A trace, visit observer, build meter, async scheduler
or host operation keeps ordinary execution.
The limit on active visit graphs doesn't bound the application's own data,
the saved boundary values, the work inside one visit or the size of a trace.

The [first-input analysis](../MapExecution/FirstInput.cs) follows the
first operation needed by a pending field. It can follow a helper call
into its result, back through a parameter, through a record projection
and into one earlier field. For a choice it can follow only the condition.
It never runs an expression to guess which branch will win. The analysis
stops at an unknown operation, an ordering edge, a capture, or after 256
edges. The ordinary evaluator handles those paths.

When the chain reaches the previous window, the runtime can ask for that
field before creating the suspended visits. It charges each helper on
the path before making the request. For a fixed inner loop with literal
bounds, the first read can lead through the same field to its seed.
The runtime charges those inner visits once. If the path mixes helper
calls and inner visits, the regular evaluator preserves the order of
both quotas. A short initial window still runs normally.

The [nested loop checks](../ScalarActivationChecks/NestedLoopChecks.cs)
compare observed and unobserved execution, cancel a reconstruction and
sample live windows while a second field still needs earlier rows.
Run them with `dotnet run --project Experiments/ScalarActivationChecks -c Release -- --block-state`.

### Storage for saved loop fields

A step can contain many operations and return just two fields. The
runtime keeps one slot per distinct output producer at a window boundary.
Two fields supplied by the same producer refer to the same slot. Reading
that slot uses the original operation and its type, so a delayed fault or
a wide integer survives a later projection. Temporary cells for the rest
of the step stay in the active window.

The [saved field checks](../ScalarActivationChecks/SavedFieldChecks.cs)
measure live memory during a large classification step, then compare
observed and deferred reads of shared fields, a skipped division and a
64-bit position. Run them with
`dotnet run --project Experiments/ScalarActivationChecks -c Release -- --saved-fields`.

### Source positions across deferred reads

An unconditional `foreach` over text can defer a private tuple in the
scalar, checked and prepared runners. A window stores scalar positions.
It reads each character from an index over the immutable text, so a
supplementary character counts as one visit. A consumer asking only
for the last token can skip creating earlier windows. A simple counter
can supply its prefix from the same arithmetic summary used in a direct
traversal. A potentially overflowing update still runs only on demand.
Counting stops when the next character would exceed the visit budget. A loop
that can break still visits its source directly and can stop before a
long suffix. An observer still sees the individual visits with no count
announced in advance.

The [character loop checks](../ScalarActivationChecks/TextLoopChecks.cs)
compare direct and indexed scans for a final token, read line positions across windows
and exercise cancellation, an overwritten fault and a required fault.
Run them with
`dotnet run --project Experiments/ScalarActivationChecks -c Release -- --text-loops`.

A single invocation keeps a four-entry text index cache. When a discarded
loop window runs again, it uses the same cache as its caller. The visit
account still belongs to that window. A lookup of the preceding scalar
uses the previous start and the UTF-16 encoding of its neighbor. This
avoids repeatedly decoding prefixes when a later field walks a source
backwards. A cached flattened string can recognize a live concatenation
without keeping that tree of fragments alive.

Run `dotnet run --project Experiments/ScalarActivationChecks -c Release -- --source-state`
for [position and lifetime checks](../ScalarActivationChecks/SourceStateChecks.cs).
The checks count decoded scalars, compare results with independently
counted UTF-16 units and exercise exact and exhausted visit budgets.

The [request checks](../ScalarActivationChecks/CompilerRequestChecks.cs)
reuse one pair of checked and prepared execution paths across valid edits,
a missing operand, quota exhaustion, cancellation and undo. They verify
the error offset after supplementary characters and check that old source
strings and published results can be collected while the runners remain
reachable. Run these from the checkout root.

```powershell
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --frontend-requests .
```

The fixed frontend returns a syntax tree. To exercise the typed compiler,
replace `--frontend-requests .` with `--compiler-requests <source-root>`
and supply a checkout containing the matching Give frontend and
`Experiments/SelfHosting/WasmCompiler` sources. This option reads the
sources, builds and reopens the entry package, then checks module headers,
identical bytes on undo and empty output on refusal. Both modes use the
managed runtime. Browser worker memory and module execution need separate
checks on the JavaScript host.

### Interrupted nested loops

When execution stops, each active loop must close after its children.
The first request for shared work owns that work. Later requests only
wait for its result. On an interrupted asynchronous request, the runtime
drains admitted providers and releases active work from the inside out.
A queued request that never started has nothing to release.

Run `dotnet run --project Experiments/ScalarActivationChecks -c Release -- --loop-stress`
to isolate the [stop and demand checks](../ScalarActivationChecks/LoopStressChecks.cs),
[held reads](../ScalarActivationChecks/LoopSettlementChecks.cs) and
[retention checks](../ScalarActivationChecks/LoopRetentionChecks.cs).
The checks hold a supplier reply through cancellation and quota exhaustion,
then return a value, report a failure or acknowledge cancellation.
The memory cases sample live windows during delayed reads and check that
completed and interrupted requests release them while the session stays
reachable. The sample budget applies to those programs only.

### Projection and quota controls

The [rotation check](FirstInputChecks.cs) carries three arrays, each
moving by one position on every visit. A selected field follows an offset
past a two-field record containing a division by zero. A second check
replaces a collection conditionally, skipping the entire earlier history
when the last visit replaces it.

[The boundary checks](LoopWindowChecks.cs) change the first field requested,
start below zero, share one charge across two fields, recover from a late
fault and exercise both host budgets at and just below the required amount.
[Conditional visits](ConditionalWindowChecks.cs) compare an observed
loop with all three unobserved paths on early stops, cross-field updates,
a failing stop test, a skipped failure and signed endpoints.

## Allocation check

The test warms a prepared entry, then counts managed allocations on the
calling thread for 1,024 and 4,096 items. This includes the scheduler and
Give calls. The larger run must allocate less than six times as much.
The following local .NET 10 Release comparison used the same Give inputs
and compiler with the previous and updated managed runners. Figures are
decimal MB allocated over one invocation, rounded to two decimal places.

| Operation | Previous, 4,096 | Shared, 1,024 | Shared, 4,096 |
| --- | ---: | ---: | ---: |
| Push two-field frames and branch after pop | 91.08 | 3.25 | 13.00 |
| Append short strings to an array | 126.62 | 1.37 | 5.94 |
| Grow a record list and independently replace each end | 95.77 | 4.42 | 17.68 |
| Write a text buffer, reset and branch | 223.51 | 2.98 | 12.34 |

The checkout [frontend](../SelfHosting/README.md) also ran `Frontend.Lex` on
`Stack.gv`, `ParcelDesk.gv` and `Sequences.gv`. The result digests agreed on
each file. For `Sequences.gv` the allocation count fell from 69.72 MB to
46.42 MB. These figures describe allocation volume. Peak live memory, elapsed
time and generated native code need separate measurements.
