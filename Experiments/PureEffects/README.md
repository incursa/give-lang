# What would an optional pure assertion check?

Run from the checkout root with .NET 10.

```sh
dotnet build Experiments/PureEffects -c Release -m:2 -nr:false --artifacts-path tmp/pure -p:NuGetAudit=false
dotnet tmp/pure/bin/PureEffects/release/PureEffects.dll
```

[Study.gv](Study.gv) uses current Give. The executable compiles it, rereads the package, checks byte stability and runs both checked and prepared execution. The only providers are a test read returning ten times its input and an in-memory journal. All proposed rules below are advisory. There is no new keyword, resumable handler or model tag.

## Keep three questions separate

1. **What does this definition introduce?** Infer a bound even when the author omits the assertion. A proposed `pure` assertion rules out the body's own host dependencies, observable writes and escapes. Check transitive calls, including validators. For the owned scalar subset use every retained host requirement, even dormant ones. A private fresh scratch write can disappear after checking confinement.
2. **What does the body demand?** Retain a separate set of possible argument positions. For a lazy map or Select, leave the callback's effects as a variable until its implementation is known. The map introduces no operation. Its application can still use the callback's operations. A claim that *every* instantiation is pure would require a pure callback bound.
3. **What does this caller supply?** Substitute actual producer identities for demanded positions. A capture shared by two invocations names one cell. Repeated calls in the callback body create distinct work. Ordered obligations remain roots even when their values are ignored. Only the existing linker supplies authority.

[Inference.cs](Inference.cs) specializes this rule to two elements and one capture. Take the observer's required positions from the checked model (`Both`, `First` or `Neither`). At each position substitute the callback's element and capture dependencies. Join possible callback names only when at least one position may be observed. Keep producer identities separate from that set. A callback or interface replacement must fit both the declared host bound and the allowed input demand. A wider allowance adds no work. An unknown implementation fails even if its result would be ignored.

| Observation at key 2 | Result | Read keys | Origin |
| --- | ---: | --- | --- |
| Shared | 45 | 2 | One captured producer, pure addition twice |
| Repeated | 50 | 2, 3 | One read inside each callback |
| Ignored | 5 | none | Neither callback demands the capture |
| Select / Skip | 20 / 0 | 2 / none | First mapped value or neither |
| AliasedInputs / DistinctInputs | 40 / 40 | 2 / 2, 2 | Same producer or two equal expressions |

The test checks real lexical lambdas against separate checked binary callback definitions. It compares a direct read with a call through the read-only helper `Refresh`. The compiler expands the helper into each caller. The test checks two, one and zero reads while requiring the declared read binding even on the unused path. The caller-to-producer mapping is supplied for these fixtures. A compiler would need the lexical mapping before lambda expansion. The analysis assumes one checked package, direct read producers, integer ports and one frame. An effect set alone gives no call count or order guarantee.

## Counterexamples

* Projecting a record leaves its spare read dormant. A validator inspecting that field forces the read and can fail. Editing just the predicate removes that demand. Both packages still require the binding.
* A body without host dependencies can succeed or divide by zero. A finite iteration may exhaust a budget. Separately, repeatedly applying the checked `Advance` transition until state 10 succeeds from 1, faults from 0 and cycles from 2 through 3. The outer driver detects the repeated complete state. This establishes divergence of that recurrence only.
* [Boundaries.cs](Boundaries.cs) uses the [ownership study](../FrozenEffects/README.md) with explicit facts for a private append helper. An exclusive builder is accepted. Escape, a write through an unmarked caller argument and a hidden logger are rejected. Extracting ownership facts from arbitrary source remains open.
* `Build(7)` returns its compile log as data alongside 49. Only literals and record construction survive in `Saved`. Reading the message causes no output. `Publish` sends it once through a separately bound ordered logger. An unused constant trying to call that logger fails with GV2015.
