# Real collection package round trips

After building the Library and ModelLanguage/Tool projects, run the following check from the repository root.

```sh
python3 -B Experiments/ModelLanguage/Checks/source_roundtrip.py \
  Experiments/Library/bin/Release/net10.0/Monad.Library.dll \
  Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll
```

The check compiles Shipping, Stops, KeyedRows, and Readings from their actual
Give sources. It compares the complete retained package bytes after
JSON → GMB → GASM → JSON, and compares the compact bytes after re-encoding
the editable listing. It also rejects a wrong profile and a forged binary
profile header. These are serialization checks; they do not execute entries
or establish compiler correctness. The selected profiles are the existing
`columns` and `lengths` profiles. No new wire version is needed for these
four packages.

The same check also compiles [Stock](../../../examples/collections/inventory/README.md). Its private page contains fields defined in another unit. The experimental `give.entries.v19` reader preserves those units. The available model profiles have no encoding for an owner change inside a record. The converter refuses that package and leaves the destination absent for text, binary and JSON output.
