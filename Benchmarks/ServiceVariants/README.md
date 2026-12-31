# Paired Quote variants

[Design and scope](Protocol.md) · [Driver staging](build.py) · [Order and contrasts](compare.py) · [Checked collection and replay](series.py)

Each experiment contains both the common seq baseline and one named candidate. Keep the original measured directories intact. The driver builder creates a variants subdirectory in each supplied workspace. It stages a copy of the Slot 05 build with the admission guard opened to the existing Slot 04 held lookup. It reuses the C# reference, isolated C# provider helper, timing harness, callback checks and independent oracle. It does not rewrite historical files. It uses symbolic links to the prepared private input, libraries and offline packs.

## Reproduce the preparation

Follow the [offline build](../ServiceLatency/README.md) for each source extraction through ServiceFollowup build.sh, controls.sh, extra.py and capture.py pin with the shared signed base archive. The separate latency build is unnecessary here. The original Slot 04 candidate directory acts as the fixed baseline. Its checked Quote build pins must match exactly. The published variant captures identify the actual baseline driver binaries reused across comparisons. A new machine or another SDK can require its own anchored baseline. The source owner provides the ordered overlay files separately. The manifest records declared patch hashes and verifies actual binaries. It does not reconstruct their source history from IL.

For trace07, use the exact seq.patch and trace07.patch, in that order, without seq3.patch. In the candidate extraction, also build and run Experiments/SequenceTraceChecks in Release using the pinned local feed. It checks traced and untraced IL, service outcomes, reentry and binary fault/cancellation behavior. Keep this separate from timing.

Run the following from the harness extraction. Use absolute paths. Build BASE once for the entire series. For another candidate supply only its new workspace to build.py and use the same BASE.

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/test_compare.py"
python3 -B "$dir/build.py" "$BASE" "$CANDIDATE"
python3 -B "$dir/series.py" --variant trace07 --baseline "$BASE" --candidate "$CANDIDATE" \
  --common "$SEQ" --patch "$TRACE" --pins "$PINS"
~~~

Every comparison has a distinct manifest. For other variants use a new name and repeat --patch once per additional applied overlay in order. Compare the full baseline image hashes and the ordered patch hashes with the proposed experiment before timing. A name does not certify the contents. Preflight checks exact artifact identities, 348 adversarial cases and all 36 complete callback traces. Active trace controls are complemented by the untraced traversals. Direct C# differs on hostile callbacks by design.

## Exclusive collection and independent replay

Only after the specific grant for this manifest, use a fresh destination and the shared host lock. Substitute the emitted digest for PIN_SHA256.

~~~sh
python3 -B "$dir/series.py" --variant trace07 --baseline "$BASE" --candidate "$CANDIDATE" \
  --common "$SEQ" --patch "$TRACE" --pins "$PINS" --manifest-sha256 "$PIN_SHA256" \
  --approved-output "$DEST" --lock "$SHARED_LOCK" --hold "$HOLD"
python3 -B "$dir/series.py" --replay "$DEST/evidence.json.gz" --sha256 "$RAW_SHA256"
~~~

The replay command alone needs neither the compiler nor the executables. It validates the gzip pin, source and control hashes, ordered work, runtime markers, timestamps and all observations. It reconstructs each arm and build contrast, including managed bytes, CPU and order groups. The raw archive contains every per-request observation, initial traversal, batch and host snapshot. The summary retains every process statistic in block order. The individual timer's coarse resolution precludes fine latency comparisons. Arithmetic flags are screening aids. Always inspect order groups and movement in the controls as well.
