# Which existing exports change implementation?

Use this inventory to find real consumers of a CIL cutoff before timing synthetic cases. It calls the library compiler's [inspection command](../../Experiments/Library/Cil.md#inspect-the-emitted-method) once per root project. It never runs the exported methods. Use .NET 10 and Python 3.10 or later from the checkout root.

```sh
mkdir -p tmp
dotnet build Experiments/Library -c Release -m:2
dll=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
python3 -B Benchmarks/LoweringAudit/test_audit.py
python3 -B Benchmarks/LoweringAudit/audit.py "$dll" > tmp/before.json
```

After rebuilding the compiler, compare on the same projects. Use `--root PATH` to point at an extracted source snapshot.

```sh
python3 -B Benchmarks/LoweringAudit/audit.py "$dll" --compare tmp/before.json > tmp/after.json
python3 -c 'import json,sys; d=json.load(sys.stdin); print(d["reasons"]); print(*[(x["project"], x["name"], x["sameProjectPlan"]) for x in d["changes"]], sep="\n")' < tmp/after.json
```

Each export records its project plan digest, CPU scheduling choice and scalar emitter decision. A second traversal checks completion roots, prior operations, grouped predecessors, signed guards and serial and value dependencies. The size check counts the fully expanded result over value inputs only, including repeated operands. It uses arbitrary precision and never constructs the expanded tree. A mismatch or inspection error fails the command.

The scan covers `.msproj.json` under Benchmarks and Experiments, excluding bin, obj and tmp directories. Imported helper projects with no public exports appear under `importsOnly`. Results include test fixtures. Counts describe available compiled methods, independent of how frequently applications invoke them. Generated manifests outside the scan, scalar Give projects with `.gv.json`, map and search emitters, inlining decisions by the JIT, and execution times are outside this inventory.

Check `changes` for new frame paths. Additions, removals and changes to the broader project plan are identified separately by the before and after records and `sameProjectPlan`. An unchanged plan helps isolate an emitter change. Confirm actual method shapes and measure identical work before attributing a speed difference. Keep both artifacts with the source revisions and compiler binaries used.

For example, in revision `b6a426d` the 41 root projects had 140 exports. Only [Count8](../Discovery/BlackFrame.gv) reported a conditional size limit, at 48 slots and 55 expanded occurrences. Its companion Detect retained a frame for division. The two reasons have different implications for preserving failure behavior.
