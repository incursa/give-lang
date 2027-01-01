# Slot 19 · Balance with shared export metadata

Use the [two-read protocol](Protocol.md) for the work, controls, order, reservation and analysis. For this slot the candidate adds desc18.patch SHA-256 e413c1470a80b01fd2abb293cd21df3d3b90c5f4eb252f1e96b9e5cd2bb3214e on top of seq and pairFive only. Keep the exact seq baseline and [Slot 11](Slot11.md) control observations. Exclude the private ValueTask variant. The paired results compare the combined candidate to seq. Observations from earlier slots do not isolate the marginal cost of moving metadata.

The checked plan, public export descriptions, driver source and inspection remain identical to pairFive. Both the emitted Give assembly and runtime change. A separate PEReader inspection on the JIT deployment found the final call in Balance changed from AsyncIndependent.Run to AsyncIndependent.RunDescriptor with one static init-only Descriptor field on the nested holder. The caller's 115 method bodies, names, signatures and RVAs match the earlier Balance.dll, with a combined SHA-256 of 2b0b221a901a137ec874faf1f7824f4375db2dec9fe351d17ebedd3e93655410. The complete caller images retain separate hashes. No claim of identical AOT instructions follows.

The [original offline procedure](README.md) applies with a fresh candidate directory. Pass the descriptor overlay explicitly. Keep the common baseline workspace and verify both target artifacts. Preflight checks the exact emitted DLLs and original 480 scenarios and 24 complete traces before the 288-process schedule can run.

~~~sh
dir=Benchmarks/ServiceBalance
sh "$dir/build.sh" "$CANDIDATE"
python3 -B "$dir/test_campaign.py"
python3 -B "$dir/descriptor.py" --baseline "$BASE" --candidate "$CANDIDATE" \
    --common "$SEQ" --patch "$PAIR_FIVE" --descriptor "$DESC" --pins "$PINS"
~~~

Only after a dedicated grant append the same four reservation arguments as in the earlier protocol. For offline replay without launching the service, use the following command.

~~~sh
python3 -B Benchmarks/ServiceBalance/descriptor.py --replay "$DEST/evidence.json.gz" --sha256 "$BUNDLE_SHA256"
~~~
