# Slot 28 · Completed roots and managed allocations

Can stage35b plus runtime31AB keep the warm cost of detached public scalars within 10% of stage35b on this caller? This is a fresh comparison of two entire revisions. Both snapshots remain enabled in the candidate, which also defers the continuation stacks. Slot 27 is frozen historical evidence and supplies the equivalence checks. These separate runs cannot isolate the effect of stack creation.

Use the [Slot 27 workloads, eligibility, negative checks, binding and sampling procedure](../Protocol.md) unchanged. The current baseline must reproduce all 201 baseline files. Both new deployments must match the old caller, all eight serialized packages, every check and all exercise rows. Only the candidate execution DLL can differ. Its digest must differ from both previous assemblies. The binary uses the legacy argument runtime31A solely to select candidate assertions. The manifest identifies the actual loaded deployment as runtime31AB.

## Decision rule fixed before collection

Use four fresh serial processes, stage35b then runtime31AB, followed by runtime31AB then stage35b. In each, run the same 18 cells in their original order. Both prepared and checked runs include Marks, Direct and Reuse at 17 and 512, plus EchoChar, EchoBit and EchoInt. Keep each process's package read, binding, first call and all twelve batches. Each batch has eight calls except one at 512. Compare medians of the last nine batches in managed bytes per call. Preserve the three warm-up batches separately.

For each cell compare candidate to its paired baseline independently for AB and BA. Report each arm's median and range and both absolute and percentage changes. Any increase strictly above 10% flags that pair. Mark a cell over the bound if either pair exceeds it. Flag any process with sample CV above 10% or range above 25% of its median. A noisy cell without a breach is inconclusive. Require both comparisons within the bound and neither noisy to clear each cell. Show all 18 decisions, including adverse controls, without pooling or trimming. Report read, binding and first-invocation deltas separately as order-sensitive diagnostics. None enters the warm decision. Values, quota, trace, identity and deployment failures invalidate the campaign. Preserve partial rows and failures. No timing, tuning, collection retries or extrapolation to other hosts.

## Offline admission and replay

Start from the [Slot 27 private workspace instructions](../Protocol.md) through the verified stage35b tree. Keep all inputs listed there. Apply runtime31AB.patch directly to a clean copy as candidate. Separately apply runtime31A.patch and runtime31B.patch in order to another clean copy. Check every patch with git apply --check --whitespace=error before applying with git apply --whitespace=error. Verify both final source trees equal efac02edeecb14ba5f70aed7929a666268c1919d before adding the frozen Slot 27 files and this directory to candidate. The driver pins the patches and both sets of affected sources. It invokes the original publishing commands with the two audit entry points redirected to Slot 28. Use the same seven-package local feed and SDK 10.0.302. Export GIVE_LAB_HOLD to the designated external reservation path and keep it absent throughout.

```sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
L="$W/admission"
D28="$W/candidate/Benchmarks/PortableOwnership/Slot28/driver.py"
gate python3 -B "$D28" prepare "$L"
# Set PIN to the reviewed manifest SHA-256.
gate python3 -B "$D28" verify "$L" "$PIN"
```

Prepare uses only check and exercise, with counters disabled. Verify launches no deployment. Only after separate approval of this exact manifest, run the allocation command once. For offline replay use the reviewed raw digest and the same manifest pin. Replay requires Python and the benchmark sources and archives, with no SDK or deployments.

```sh
guard
GIVE_SLOT28_APPROVED="$PIN" python3 -B "$D28" allocation "$L" "$PIN"
guard
python3 -B "$D28" replay "$L/allocation/raw.json.gz" "$RAW_PIN" "$PIN" > "$W/replay28.json"
gate cmp "$L/allocation/summary.json" "$W/replay28.json"
```
