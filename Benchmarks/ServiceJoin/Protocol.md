# Slot 22 · Balance with three paired builds

Compare candidate vs seq as primary and candidate vs desc18 as the direct secondary. Include desc18 vs seq as a diagnostic. Use only this slot's paired measurements. Keep [the Balance protocol](../ServiceBalance/Protocol.md), including its caller, arms, cached responses, held Asset with concurrent Offset admission, clocks, deployment controls and analysis. Every build supplies its own direct and matched C# controls. The original seq and [desc18](../ServiceBalance/Descriptor.md) binaries and prior expected traces are required for admission. No old timings enter the comparisons.

## Inputs

Extract b100aebbecf4087dd3efb3c330590678d808e6d5 into private source folders and apply sequentially with patch -F 0 -p1. Seq stops after the first patch. Desc18 stops after the third. The candidate includes all four.

| File | SHA-256 |
| --- | --- |
| seq.patch | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 |
| pairFive.patch | 2d5519bbd752b2ee74c9a167181230de8370759f52fb058dc178e81d79be5b4e |
| desc18.patch | e413c1470a80b01fd2abb293cd21df3d3b90c5f4eb252f1e96b9e5cd2bb3214e |
| join22prod.patch | 2f84716f961aa0779d3f2d4612a85ab5d338b4cda9fedc385e848cd07c51ecd2 |

The emitted MatchedFlows.dll from desc18 and candidate is identical. The runtime differs. [Decoded CIL](retained.txt) shows the desc18 operand array and Task[] overload of WhenAll. The candidate passes two tasks to Join, calls the ReadOnlySpan overload and constructs its input array in the catch handler. A separate PEReader check matched 115 caller method bodies, names, signatures and RVAs between the two builds with digest 2b0b221a901a137ec874faf1f7824f4375db2dec9fe351d17ebedd3e93655410. The complete caller DLLs differ. This inspection concerns managed input, without predicting Native AOT machine code or the net allocation effect. The completed case skips Join and serves as a negative control.

## Admission and schedule

Run 720 control checks and 36 full 2,048-ID traversals. Confirm the 120 outcomes for each build and deployment against the archived controls, including precancellation, faults, trace, cleanup and both provider release orders. Assert the full ordered event stream, admission and completion counts and digest for each traversal. No intentional failures enter timing.

Keep Slot 19's exact seeded primary order. Insert the three desc18 arms as a group at position 0, 1 or 2 in odd blocks, rotating in that order twice. Use the same arm permutation for every build within the cell. Reverse every even block in full. Each build order occurs twice per cell. Each build leads each rival six times. Run 12 blocks × 2 cases × 2 deployments × 3 builds × 3 arms = 432 fresh serial processes under one shared lock and grant. Freeze before measurement, verify both ends and preserve partial rows on failure. No automatic retries, filtering or pooling.

Report process medians of batch means, paired ratios, odd/even and actual build-first groups, managed bytes and process CPU separately. Use positions 3 and 10 of each sorted 12-pair sample and flag absolute median changes of at least 5% when that exploratory interval excludes parity. Include slowdowns, reversals and C# drift. Quantized per-request clocks are diagnostic only. These results would describe this host and workload, without identifying the cost of a single instruction.

## Reproduction

Use the [Balance offline procedure](../ServiceBalance/README.md) through the candidate build and supply the retained baseline and descriptor work directories. Use the same private feed and build environment as that procedure. Keep the inspection output outside the source tree.

~~~sh
dir=Benchmarks/ServiceJoin
dotnet build "$dir/Inspection" -c Release -m:2 -nr:false --source "$CANDIDATE/feed" \
  -p:UseSharedCompilation=false -p:NuGetAudit=false --artifacts-path "$CANDIDATE/inspection"
for w in "$MIDDLE" "$CANDIDATE"; do
    dotnet "$CANDIDATE/inspection/bin/Read/release/Read.dll" "$w/balance/jit"
done >"$CANDIDATE/retained.txt"
cmp "$dir/retained.txt" "$CANDIDATE/retained.txt"
python3 -B "$dir/join.py" --baseline "$BASE" --candidate "$CANDIDATE" --middle "$MIDDLE" \
  --common "$SEQ" --patch "$PAIR_FIVE" --descriptor "$DESC" --join "$JOIN" --pins "$PINS"
~~~

After a dedicated grant only, append the four reservation arguments from the Balance procedure. Offline replay requires the archived lab files and no build or measurement.

~~~sh
python3 -B Benchmarks/ServiceJoin/join.py --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~
