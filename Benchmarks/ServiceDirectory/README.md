# Directory comparison

[Protocol](Protocol.md) · [Driver builder](build.sh) · [Matched C#](Matched.cs) · [Controls](Checks.cs) · [Validation and replay](campaign.py)

Use clean b100aebbecf4087dd3efb3c330590678d808e6d5 extractions. Apply seq.patch 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 to both, then the selected overlays to the candidate. The implementation owner supplies the patches separately. Prepare the [offline service workspaces](../ServiceLatency/README.md) through ServiceFollowup build, controls, extra.py and capture.py pin. Existing frozen Quote workspaces can supply the compiled MatchedFlows.dll and matching runtime unchanged. The builder creates a fresh directory subfolder per workspace. Use absolute paths and repeat --patch for every additional production overlay in application order.

~~~sh
dir=Benchmarks/ServiceDirectory
python3 -B "$dir/test_directory.py"
sh "$dir/build.sh" "$BASE"
sh "$dir/build.sh" "$CANDIDATE"
python3 -B "$dir/campaign.py" --baseline "$BASE" --candidate "$CANDIDATE" \
  --common "$SEQ" --patch "$TRACE" --patch "$GUARD" --patch "$DIRECT" --pins "$PINS"
~~~

Review the ordered overlay list and artifact pins before collection. A hash records the input patch but cannot by itself establish a binary's origin. Only after a dedicated grant, append the same reservation flags as [ServiceVariants](../ServiceVariants/README.md) to the last command. Choose a new destination. Replay alone needs no build or timing.

~~~sh
python3 -B Benchmarks/ServiceDirectory/campaign.py --replay "$DEST/evidence.json.gz" --sha256 "$RAW_SHA256"
~~~
