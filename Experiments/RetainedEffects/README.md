# Advisory effects on retained Give entries

From the repository root, run

```sh
dotnet build Experiments/RetainedEffects -c Release -m:2 -nr:false --artifacts-path tmp/review
dotnet tmp/review/bin/RetainedEffects/release/RetainedEffects.dll
```

The fixture compiles two real Give units, rereads the checked entry package, and reports each export's retained calls and host declarations. The tests use in-memory providers and run both checked and prepared execution.

## Three different questions

* **Which contracts must link?** Inspect every retained body and reconcile all host sites against the checked requirement set, including dormant sites. Keep exact names, signatures, effect, resource and groups. Even a hand-authored host declared pure needs an implementation and a binding.
* **Which sites might run?** Follow calls and iteration steps from the exported entry using each body's checked slot closure. A dormant site remains a link obligation. A possible site may be skipped by a guard, a failure, zero iterations or a caller's narrower projection. This is a conservative definition-level summary. Repeated operand IDs show sharing within a frame.
* **What ran?** Compare independent host traces with the summary. The caller supplies an explicit allowlist. The advisory code cannot create a provider, change argument demand, or add a completion root. The unused argument in Lazy requires a binding and produces no event. Batch has one ordered site in a step body and zero or three attempts. A failed Ticket validator prevents Append.

## Facts lost in lowering

| Source observation | Retained evidence | What a compiler hook would add |
| --- | --- | --- |
| Bound Base is 12 and its initializer spells Total | Fixed calls Base, whose only slot is a literal | Resolved build-only dependencies from DeferredBody.BuildEdges and the selected declaration revisions |
| A lambda has a bound result type | Capture has two calls sharing one producer. Inline expands into two reads | Lexical origin and BoundLambda capture-to-slot mapping before expansion |
| Hidden contains a call to Cost | Both host operands survive as dormant requirements. The call itself disappears | Resolved calls before pruning, including rejected effects |
| A type names a predicate | A retained predicate call and Require gate | Attribution to a type, parameter, source clause or explicit Require |
| Local variables may be reassigned | Slot identities and argument positions | Ownership, escape and alias facts about mutable storage |

The analysis addresses retained entry calls and step bodies. Linked scalar libraries are host-free boundaries and their internal calls are outside this report. Source spelling and generated helper names are not used to resolve identities. The report is advisory and makes no staging, purity or termination guarantee. No new syntax, model fields or authority rules are introduced.
