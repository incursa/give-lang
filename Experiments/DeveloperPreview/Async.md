# When a Give program waits

**Design under test, 19 December 2026.** This specifies the intended behavior of an asynchronous call to a linked Give entry. Today's synchronous entry points keep their behavior. The first application uses existing `read` and `ordered` declarations. There's no change to the source grammar. See [demand and completion](Language.md#demand-failure-and-completion) for the underlying evaluation rules.

## A request with two lookups

A fulfillment library validates a 12-byte big-endian order. The first eight bytes hold a positive signed operation ID. The remaining two unsigned 16-bit fields are a positive SKU and unit count. The caller supplies the ID and keeps it for reconciliation. A malformed frame fails before either lookup.

```give
read int Available(int sku);
read int UnitPrice(int sku);
ordered fulfillment long Publish(long id, int sku, int units, int charge);
```

The library checks both stock and price, then calculates a charge in cents using checked arithmetic. A shortage returns `-1` without multiplying or publishing. Zero is a valid charge. A successful submission returns a positive receipt.

An important detail is **which inputs a function actually needs**. A condition like `stock >= 0 && price >= 0` must skip the price lookup when stock is negative. A comparison inside `Minimum(stock, price)` needs both inputs. A runner with two free read slots must start both eligible lookups before waiting for either one. The caller can use the same code with cached values or genuinely suspended lookups. These examples differ in their observable reads.

## What a program may rely on

| Question | Guarantee |
| --- | --- |
| What can wait? | One invocation can suspend at a demanded provider operation or while waiting for a receiver. A waiting invocation leaves the caller free to process another request. An already completed operation may run inline. |
| What can start? | Check provider signatures, resource identities and capabilities before running the entry. Apply receiver order, then branch guards, then successful prerequisites, then the operands the operation requires. A call passes its arguments lazily. A projection may request just one field. A skipped branch never starts its provider. |
| What is shared? | All uses of one occurrence share one outcome, including a failure. Two occurrences of the same provider are distinct. Calls, loop visits and separate requests retain distinct local state. Request limits apply across suspensions. |
| What can overlap? | Independent demanded reads may be in flight together within the host's bound. A free read slot gives no permission to run an unselected branch. Ordered effects respect their graph predecessors and use the same receiver queue across linked requests. A whole-receiver claim conflicts with every group. |
| What crosses a wait? | Owned values and invocation-local computation state. Snapshot mutable inputs before returning control and validate provider outputs before releasing the receiver. Preserve the existing restrictions on borrowed storage. A suspension cannot extend a borrow. |
| What finishes? | Settle every admitted operation, the requested result fields and required completion roots. A provider is responsible for completing cleanup before it reports settlement. Release a resource once for each acquisition, including after a failure. A returned value cannot precede outstanding obligations. |

### Failure and cancellation

Order simultaneous failures by the program's dependency order and then the order of roots, regardless of when providers finish. The order is the consuming operation’s input order through actual parameter bindings. With two provider failures, `Minimum(stock, price)` reports the stock failure and `Minimum(price, stock)` reports the price failure. Numbering host slots differently has no effect. In a `serial` block an earlier binding must succeed before a later one can run. Return the first escaping failure. A source-level value recovery can handle an eligible checked value failure. A provider fault, denied capability or exceeded request limit cannot become a default value through that recovery.

A cancellation request stops further admission when observed. Withdraw queued claims, signal providers that have started, and wait for them to settle. A provider can delay cancellation by ignoring that signal. A deadline can request cancellation but cannot prove a remote operation stopped. If the request is canceled before the final result check, the retained entry reports cancellation even if a provider fails during the drain. Record that provider outcome for diagnosis. A provider reporting cancellation without a matching request is a provider failure. A completed request is final.

Return only an owned, checked result after the final cancellation check. Canceling the request and canceling an external write are separate operations.

### Publication and recovery

| Evidence available to the caller | Safe action |
| --- | --- |
| No publication was admitted | Treat this invocation as having made no write. |
| The receiver confirmed a receipt | Keep the receipt with the operation ID. A later cancellation cannot erase the write. |
| Publication started and confirmation is missing or invalid | Report **outcome unknown** with the operation ID. Query the original publication by ID before any retry. A fresh submission could encounter a shortage and skip publication entirely. That shortage says nothing about the earlier write. |

The runner never retries a write. Ordering alone provides no durability or protection from a second submission. A host offering idempotent resubmission must durably bind the ID, the operation's contents and the recorded receipt, and reject reuse of that ID with different contents. The example host can demonstrate this within one process. Restart safety needs durable storage. A failing or truncated debugger trace is never a receipt.

## What the runtime must expose

A host needs the operation identity and authoritative write outcome even if ordinary result delivery fails. A debugger needs a bounded view of the logical invocation, source occurrence, pending receiver or read, cancellation request and final settlement. Observations must never start a lookup, reissue a write or alter the result. Distinguish provider completion from the later use of its value. If evidence is incomplete, mark it incomplete.

## Trying the retained runner

An embedding links an `EntryPackage` to explicitly granted operations. Construct an [AsyncEntryRunner](../MapExecution/AsyncEntryRunner.cs) with the resulting `LinkedEntry` and a provider returning `Task<object>`. Use `RunAsync` for prepared execution and `RunCheckedAsync` for the checked path. Both accept an optional cancellation token, iteration controls and a fresh [AsyncEntryLog](../MapExecution/AsyncEntryLog.cs). Per-request pending provider calls default to 32 and can be bounded from 1 to 256. A queued claim consumes a slot. Share an `EffectDomain` across links to the same physical receiver.

`Read()` returns a snapshot of the ordered observations. To wait for another event, pass its event count to `WaitForChangeAsync`. Stop waiting once the snapshot is finished or truncated. Withdrawing this wait leaves the request active. A recording has one owner request and holds up to 4,096 events. It contains provider names, plan slots, occurrence numbers and phases. An occurrence distinguishes repeated visits to a slot in one request. A slot alone cannot identify the original source. Keep the request, exact compiled model, body and source identity together. Truncation preserves the prefix and prevents full replay.

[Bookshop](../LibraryDesk/README.md) uses a read declared by a pinned library. Approve one in-memory table before starting a request. A local answer can skip every read. A missing row fails at the host. The CLI and editor use the same call and visit limits. A full recording buffer stops observation while execution can continue to a known result. A partial history cannot be replayed.

[Shipping quotes](../ShippingQuote/README.md) show how a result projection can skip a read, how independent requests stay separate in the editor and when a tariff edit invalidates a session.

[Finite schedule checks](../SuspensionChecks/README.md) cover representative demand and failure orders. [Fulfillment](../Fulfillment/README.md) supplies a real local provider, a bounded desktop walkthrough and separate lost-reply controls. [Give.Http](../TypesBcl/Http/README.md#waiting-for-a-response) exercises the same runtime with held response streams, cooperative deadlines and receiver contention.

## Implementation and target boundaries

* The retained .NET experiment uses a task-returning provider and an invocation cancellation token. The scheduler owns the mutable continuation state. Blocking on a task or assigning one waiting thread to each request does not satisfy the suspension guarantee. Hosts must return control when they have incomplete work.
* The same source and pinned model must work in checked and prepared execution. Test immediate results, both release orders, simultaneous faults, a skipped price read, cancellation before and during each phase, receiver contention, cleanup and lost acknowledgements. Keep independent input and arithmetic oracles.
* The portable numerical boundary is the pure three-integer quote. Test it separately in CIL JIT, Native AOT and Wasm. These targets do not acquire a transport, a receiver queue or an asynchronous host by compiling the quote. A target lacking required capabilities must decline before execution.
* Existing [CLR export paths](../Library/Cil.md#exports-with-clr-reads-and-ordered-effects) have their own failure aggregation and cancellation behavior. The retained entry policy above applies to this new boundary. A future common profile must account for those differences explicitly.

This design leaves syntax for task values, long-lived streams, cancellation handlers and borrowed state across waits open. The first test is whether an ordinary library and app can express the journey above without binding program meaning to a particular scheduler.
