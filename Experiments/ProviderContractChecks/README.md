# Closed provider check

Run the persisted CIL checks in an isolated .NET 10 checkout with an empty package feed.

```sh
export DOTNET_PROCESSOR_COUNT=2
work=$(mktemp -d)
mkdir "$work/feed"
dotnet build Experiments/ProviderContractChecks -c Release -m:2 -nr:false \
  --source "$work/feed" -p:NuGetAudit=false --artifacts-path "$work/check"
dotnet "$work/check/bin/ProviderContractChecks/release/ProviderContractChecks.dll"
```

## What is bound

The usual CLR export accepts a delegate on every invocation. Its binding check
proves that the delegate exists. The delegate can still return null, suspend,
fail, change the execution context or ignore cancellation. A linked
`HostBinding` identifies a declared contract and possible receiver scope.
Neither it nor a package pin identifies executable code behind that delegate.

The [example](Program.cs) compiles two separate source functions.

```text
int Query(int id) { return Lookup(id); }
int Rate(int x) { return x * 3 + 1; }
```

`Cil.ReadRevision(query, rate)` hashes the two verified named plans in fixed
role order. Pin this revision at the point of approving a binding. Pass that
saved value to `Cil.EmitWithBoundRead("BoundChecks", "Demo.Service", query,
2, "Lookup", rate, revision)`. Recomputing the pin from a candidate every
time would provide no stale-input check. The pin detects plan changes only.
It grants no authority to omit a check.

The ordinary `Demo.Service.Query(int, Func<int,CancellationToken,Task<int>>,
CancellationToken)` remains available. The opt-in companion
`Demo.ServiceBound.Query(int, CancellationToken)` has **no provider parameter**.
For this binding the compiler checks all of the following.

* The whole service is one int argument and the requested unary int read,
  with no group, guard, extra root or other work. Ordered operations do not qualify.
* The entire implementation is verified and small enough for compact integer
  emission. It accepts one int and has no imports, including dormant imports.
  It uses only parameters, constants, copies, wrapping addition, subtraction,
  multiplication and signed less-than. Every operation is total over int32.
* The compiler emits the actual implementation as a private static method
  in that assembly. It produces the task itself with `Task.FromResult<int>`.
  No arbitrary assemblies are inspected or loaded to infer these properties.

With an uncancelable token and tracing disabled the bound entry calls this
implementation directly. There is no provider task to inspect or await.
Tracing or a cancelable token sends the exact same generated provider through
the ordinary entry. The runtime retains admission, settlement and cancellation
behavior there. A stale pin, wrong occurrence or unsupported valid body returns
the ordinary image byte for byte. Invalid graphs fail verification.

[Evidence.cs](Evidence.cs) checks emitted instructions, method targets and
both branch destinations for the example. Runtime controls cover changed
and stale bodies, synchronous and asynchronous faults, null delegates and
tasks, matched and foreign cancellation, pending cleanup and late failures.

This is an opt-in programmatic emitter experiment. It builds the ordinary
image first for validation and exact fallback, then emits the companion image
on success. There is no automatic CLI specialization, general CLR body prover,
speed claim or change to dynamically supplied callbacks.

## One sealed read in an ordered service

[Sequence.cs](Sequence.cs) loads the actual
[Quote project](../../Benchmarks/MatchedNext/Service/Quote.msproj.json).
It pins slot 3 and the verified pair of Quote and Rate plans. For services
with multiple imports the revision also includes callback order, since the
same execution plan can have a different positional delegate ABI.

The optional argument below saves the tested assembly to a **new file**.
Use the runtime from the same build.

```sh
checks="$work/check/bin/ProviderContractChecks/release"
dotnet "$checks/ProviderContractChecks.dll" --emit-quote "$work/Quoting.dll"
cp "$checks/Monad.Runtime.dll" "$work/"
```

From C# with those two references and two host delegates of type
`Func<int, CancellationToken, Task<int>>`, the caller explicitly chooses
the bound service or supplies its own lookup each time.

```csharp
var receipt = await Quoting.ServiceBound.Quote(5, authorize, publish, token);
var other = await Quoting.Service.Quote(5, authorize, lookup, publish, token);
```

The companion fixes only the one reachable unary read of the service argument.
It must have no explicit success predecessors. Every other import must be
ordered. Both the original and specialized graphs must pass verification and
the integer sequence proof. Grouped resources, independent admissions and
expansion past 256 slots stay on the ordinary API. No CLI binding is inferred.

For an unobserved call with an uncancelable token, the compiler inserts Rate's
total arithmetic under the original guard. A gated copy preserves the result
even for identity and constant implementations. Replanning restores ordered
predecessors after renumbering signed guards, operands and success edges.
Authorization and publication still invoke arbitrary callbacks through the
usual checked boundary. Each can fail, suspend or reenter. Denial skips the
arithmetic and publication. For request 5 and a grant, Rate returns 16,
publication receives 755 and the service returns the publisher's receipt.
Tracing or any cancelable token uses the original sequence with the same
private compiled Rate and the original slot numbers.

The checks inspect persisted CIL for the two dispatch gates and both call
targets. In the untraced sequence the lookup invocation and completion check
become multiply and add. The callback fields, invocation sites, completion
checks and resume labels each go from three to two. This is instruction
evidence only. The companion adds code to the assembly.

### Trace decision in the private core

The compiler creates a private nested type on the fallthrough of the wrapper’s
two tests. The emission proof is tied to that exact type. Only its sequence
omits the second recorder lookup, trace branch, observation local, traced
interface and traced continuation. Public sequence exports still support both
paths. The unobserved path passes through synchronous delegate null validation,
frame initialization and ordinary untraced admission. No callback, context
switch or suspension occurs between the wrapper decision and admission.

The instruction checks cover that entire interval and both null checks.
The runtime checks vary the synchronization context and an async-local value
inside authorization, open a trace for a nested call, then replace the caller’s
recorder while authorization is held. The nested call has its own decision.
The outer call stays with its initial recorder, if any, and keeps slots 2, 3
and 7. A later observer receives no transitions for an earlier invocation.
