# What a method signature leaves unsaid

A console read and a localized greeting both map text to text. A caller can discard an unused greeting. Dropping a line read changes which answer the next prompt receives. [This prototype](contract.py) makes the difference part of the requested view of a value. It adds no MonadSharp syntax or runtime features.

Run from the repository root with Python 3.10+ and the .NET 10 SDK. Builds use a temporary directory and an empty local package feed.

```sh
python3 -B Benchmarks/Contracts/check.py
python3 -B Benchmarks/Contracts/check.py --json
```

The JSON report contains one entry per substitution with member, issue code, expected and actual evidence. Incompatible entries are intentional negative controls. The process fails if a verdict differs from its oracle. No callback values or process-specific scope addresses appear in the compatibility results.

## Substituting a value

A `Requirement` holds method contracts and can demand a nominal interface identity or a session claim. A `Value` offers bindings and explicit declarations. `check(requirement, value)` returns a list of mismatches. An empty list means the value supplies the requested view. A malformed contract raises `ValueError` before it can be used. See the [executable cases](check.py).

| Decision | Rule in this experiment |
| --- | --- |
| Shape | Match method names, argument order and result types exactly. A provider may expose extra methods. |
| Interface | Require the actual declaration token as well as the shape and behaviors. Reusing its spelling has no effect. |
| Effects and demand | A pure transform, a discardable lookup and an ordered input consumption have different obligations. An eager provider fails a deferred requirement. |
| Identity | Preserve the partition into receivers in both directions. Names can change consistently. Bind related methods to one host scope. Distinct receivers need distinct scope witnesses. |
| Access | Match the set of groups and admission mode exactly. A shared claim allows concurrent readers. Intersecting claims conflict when either is exclusive. Additional exclusion can prevent promised overlap. |
| Completion | Every visible call must join cleanup and propagate errors. Unknown promises fail. Required scoped borrows, cancellation safety, ordinal commits and whole updates must be explicitly attested. |
| Session | A two-step size announcement and fill must use the same cursor without another consumer interleaving. The host can grant ownership across the whole sequence. Separate method claims alone cannot establish it. |

## What the tests establish

The CLI compiles three projects. The checker uses their public `api.json` callback signatures, effects, resources and groups. It neither imports compiler internals nor executes these DLLs. [AdvanceBoth](../../Experiments/ResourcePilot/Rules/Cursors.msf) has two independent advances and one exclusive snapshot covering both groups. [Meet](../../Experiments/Dialogue/Rules/Conversation.msf) has invocation-local terminal order. Sharing a whole conversation requires an additional host guarantee. [Candidate](../Access/Access.msf) permits omission of a fingerprint. Hosting that lookup behind a shared claim and canceling it safely require separate evidence.

The host fixtures supply identity, cleanup and failure promises explicitly. Metadata alone fails those checks. Existing generated grouped methods are exclusive. Shared-reader admission is modeled here and separately implemented in the [Access host](../Access/README.md). Matching declarations cannot detect a dishonest provider, hidden alias or direct mutation that bypasses the scope.

The [gated Python probe](stream.py) adapts the streaming source's `NextLength` and `Fill` pattern with a one-byte borrow, asynchronous fill and a host-owned close. It checks zero demand, taking one item, end of input, one cancellation during fill, each failure separately and a fill failure followed by cleanup failure. It holds cleanup open to check the session remains owned. The combined failure preserves both errors through Python exception chaining.

Separately, the [actual C# streaming benchmark](../Streaming/README.md) processes 32 generated chunks twice. Serial and bounded runs must agree on decision and payload digests. The bounded run must stay within two workers, three items and 65,536 charged bytes, then finish with zero active workers and zero outstanding credits. This is a finite behavior check. It provides no speed estimate, heap bound or proof for arbitrary schedules.
