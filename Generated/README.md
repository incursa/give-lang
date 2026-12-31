# Generated v0 validation

From a Release build, run the same seed and count through both frontends.

```sh
dotnet bin/Release/net10.0/Monad.dll generate 20261211 4096 tmp/witnesses
dotnet bin/Release/net10.0/Monad.dll generate-text 20261211 4096
```

The second command checks plain and trivia-rich text, exact reconstruction, binding, source locations, graph equivalence and modeled observations. Each rendering repeats the same fault scripts, so the runs overlap the first command. Use the printed case label to reproduce a failure with the same generator version and seed.

`Monad.GeneratedChecks.Test()` runs a fixed regression batch in memory.
`Monad.GeneratedChecks.Search(seed, count, directory)` runs a positive number of generated programs and writes the two reduced negative controls to the supplied directory. Both methods throw on unexpected failures or incomplete exploration. Search saves the first unexpected behavioral counterexample before throwing.

The summary records the generator version, signed seed, program count, script count and schedule count. A generated case number is zero-based. To reproduce case N, run the same version and seed with count N + 1. The two controls are fixed across seeds. Their totals include the original and reduced sources and both corresponding mutants. Totals exclude reducer trials and standalone assertions.

For example, after calling `Search(20261211, 128, "tmp/generated")`, run these commands from the repository root.

```sh
dotnet bin/Release/net10.0/Monad.dll replay tmp/generated/generated-v1-seed20261211-disabled-port.json
dotnet bin/Release/net10.0/Monad.dll replay tmp/generated/generated-v1-seed20261211-missing-success.json
```

Each v0 Witness stores the reduced source, graph, fault IDs, ordered frames and actual observation. Replay recomputes the expected observation. Both controls should report `reproduced=true`, `canonical=false` and `matchesSource=false`. The disabled call must publish nothing. The failed helper read must preserve the forwarded result and suppress the write. A timing violation can still have `matchesSource=true`. The separate permission checks examine when an attempt occurred.

## Coverage and limits

Version v1 chooses among seven scoped layouts with nested helpers. It varies data references, forwarded outputs, guards, resources and effect kinds. Bounds are six lowered nodes including copies, two named resources and two levels of explicit if, serial or par regions across calls. Opaque effects use the wildcard. Cases may repeat.

Each program runs without injection and with each single effect fault, including faults in inactive arms. Each script explores every eligible schedule with a cap of 721. Six distinct transitions permit at most 720 permutations. The checker derives permission from source scopes and observed primitive outcomes. It trusts those outcomes for data and branch selection, with the separate source evaluator checking the drained observation.

Reduction tries deletions and earlier references until no single allowed edit preserves a valid source and the same issue at the same target under the same fault IDs. Controls also preserve the mutation site and the forwarded payload. The search is local. It makes no claim of global minimality, exhaustive source coverage or real execution safety.
