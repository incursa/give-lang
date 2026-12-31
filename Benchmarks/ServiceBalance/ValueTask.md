# Slot 15 · Balance with private ValueTask results

Follow the [two-read protocol](Protocol.md) for cases, arms, controls, measurements, order and criteria. For this separate slot only, add pair-vt-prod.patch SHA-256 4180b80f3a95c11f8c7a717646bf712cd7edf80fb6fb7c8e56b2afb85a727041 after pairFive in the **candidate**. The baseline remains the exact seq binaries used in [Slot 11](Slot11.md). The candidate must keep the previous pair plan, inspection, emitted MatchedFlows.dll, driver sources and full control observations. The runtime changes. Binary, admission and provider methods use private single-consumer ValueTask results. The generated service and CLR callbacks retain their Task interfaces.

Run all 288 fresh processes only with a new grant. Compare cached and held independently. The comparison measures the combined candidate against seq. Slot 11 is a separate historical control. Differences between two slots do not directly isolate the incremental cost of ValueTask. Managed allocation is independent of the time criterion. Preserve regressions, host variation and C# drift.

Use the [offline preparation](README.md) with the additional overlay in a fresh candidate directory. Keep the existing baseline. Supply absolute paths and fresh destinations.

~~~sh
dir=Benchmarks/ServiceBalance
sh "$dir/build.sh" "$CANDIDATE"
python3 -B "$dir/test_campaign.py"
python3 -B "$dir/value_task.py" --baseline "$BASE" --candidate "$CANDIDATE" \
    --common "$SEQ" --patch "$PAIR_FIVE" --value-task "$VT" --pins "$PINS"
~~~

For approved collection only, append the same four reservation arguments as in the earlier protocol. For replay, run the following without any service launches.

~~~sh
python3 -B "$dir/value_task.py" --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~

## Driver identity

A stricter preliminary byte comparison of the rebuilt JIT caller failed before timing. The two Balance.dll binaries embed different build paths and have 73 differing bytes. A separate PEReader check compared all 115 method bodies, including method names, signatures, RVAs and exception regions. Both produced SHA-256 2b0b221a901a137ec874faf1f7824f4375db2dec9fe351d17ebedd3e93655410. The campaign checks the generated source, runtime configuration and dependencies, and pins each complete driver separately. The emitted Give assembly itself must be byte-identical. No assumption of identical AOT instructions follows.
