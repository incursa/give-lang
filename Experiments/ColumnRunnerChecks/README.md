# Checked column execution

Run the following commands from the repository root with the .NET 10 SDK and the matching column model and storage changes.

```sh
dotnet build Experiments/ColumnRunnerChecks -c Release -m:2 -nr:false
dotnet Experiments/ColumnRunnerChecks/bin/Release/net10.0/ColumnRunnerChecks.dll
```

The checks construct verified plans directly and reread their wire representations. They exercise scalar checked and proof-guided execution, checked and prepared entries, compositions, block steps, iteration and folds. All 14 scalar ports pass through count, lookup, append and replacement. The codec supplies expected encodings. Separate controls check invalid payloads and execution policy.

## Dispatch and accounting

Only a pure `Apply` with an exact `ColumnOperation` name and owned byte storage enters the column codec. The existing schedulers settle guards, predecessors and strict operands first. Ordinary named calls and host bindings retain their own dispatch. A column-looking suffix cannot change the host's authority or sequencing.

For a metered checked entry the codec calls the invocation's debit callback before scanning, reading variable payloads and preparing outputs. This replaces ordinary input and result accounting for that one operation. A shared literal is still admitted once. Publication has a separate output limit. The exact-budget checks also run with one fewer byte. They distinguish refused work from already debited scans.

A malformed window yields `InvalidValue` (5), including a bad later cell during lookup of an earlier one. A valid window with an invalid index yields `Bounds` (3). Normal recovery handles those value failures. Work-limit refusal and cancellation escape recovery. Inline windows include the 44-byte header within the 1 MiB limit. Existing verified frozen tables retain their own access path.

These are finite execution checks. They do not cover frontend syntax, deployment targets or arbitrary input corpora.
