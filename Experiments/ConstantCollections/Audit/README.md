# Constant collection quota audit

Run from the repository root with the .NET 10 SDK. No external packages are needed.

~~~sh
mkdir -p tmp/audit-feed
dotnet build Experiments/ConstantCollections/Audit -c Release --source "$PWD/tmp/audit-feed" -p:NuGetAudit=false
dotnet Experiments/ConstantCollections/Audit/bin/Release/net10.0/Audit.dll --strict
~~~

The Lines tests check the package and scalar results, detached arrays, lazy projection versus strict publication, failed decoding, exact payload sizes and first diagnostics on cache misses. A shared row value is built once but published once per output field. Empty rows still use four bytes each. The large fixture reaches both 65,536 items and 1 MiB with 16 iterations.

The second section compares identical source under the scalar binder and package compiler. A simple helper can expand into the scalar graph while the package retains a checked call during initialization. The audit compares data budgets without imposing equal slot counts. The two evaluators charge each demanded literal site once per initializer. Separate equal literal sites still count separately. Strict inputs settle before a scan or reservation. Conditional arms remain lazy. The release suite passes `--strict` to reject any difference in data or fault boundaries. Omit it to inspect differences while keeping all line sequence assertions active.
