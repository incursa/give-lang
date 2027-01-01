# Generic import checks

This project exercises the source and sealed template paths through the public
compiler API. Run it from the repository root with .NET 10 and the compiler
from this checkout.

```sh
dotnet build Experiments/GenericImports -c Release -m:1 -p:NuGetAudit=false
dotnet Experiments/GenericImports/bin/Release/net10.0/GenericImports.dll
```

Pass `--page examples/collections/Page.gv` to also compile the eight-field Give.Collections
sample as a source library and as a sealed module. The sample is external to
the test project. The extra check compares the executable bytes and exercises
both index boundaries and a replacement through the two runners.

The fixtures check the following behavior.

- Cold builds and updates from a prior package produce the same retained bytes
  and visible declarations across template edits, file moves, unit role changes
  and nested imports. Invalid edits must fail in both builds.
- Open bodies are checked without a caller. Library formals stay local, and
  hidden helpers, stale labels and ambiguous imports grant no access.
- [Private helpers in template libraries](Program.cs) can access their own
  library's columns. Two libraries and a caller each have a distinct `Bucket`.
  Only public helpers appear in client lookup. Private edits invalidate a
  binding even if the export names and signatures stay the same. Modules
  that use this feature declare `privateTemplates` in v49. The
  [index example](../../examples/collections/inventory/movements/README.md)
  uses private bucket, resize and replacement helpers. The
  [name index](../../examples/collections/words/README.md) includes a
  private scalar calculation. [Its checks](../GenericPairModules/Program.cs)
  also cover a client declaring the same helper names, a changed pin,
  stale lookups and invalid unused bodies.
- Updating private validators or transitive dependencies changes the result or
  rejects the initializer. Checks run against reread entry packages with no
  host callbacks. Build-only helpers stay out of the emitted closure.
- Module pins cover the exact v12 bytes. A recomputed hash cannot repair
  inconsistent metadata or a false version. An editable path can match a
  pinned diagnostic path. Multiple editable matches suppress lookup.
- The UTF-8 expansion budget applies on both cold and cached builds.

These are finite regression fixtures. They do not cover CLI packaging or
editor UI behavior. Printed hashes identify the exact inputs and results of
the run and are not used as caller approval.
