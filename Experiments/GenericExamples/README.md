# A tariff lookup written in Give

[Tariff.gv](Tariff.gv) defines a private three-field `Rack<T>`. The same `At<T>` and `With<T>` functions work on service names and on rates. Each Rate requires a nonnegative price and a positive transit time.

The initializers create two revised racks by replacing slot 1. The old rate remains available to customers using the retired spelling. The application exports only Tariff.main(string key), which returns cents.

| Input | Cents | Source |
| --- | ---: | --- |
| ground | 120 | Unchanged ground price |
| rail | 230 | Original price under the retired name |
| train | 270 | Updated price under the new name |
| air | 590 | Unchanged air price |
| Other text | 0 | Fallback |

The lookup uses exact string comparisons. Out-of-range reads take the caller's fallback. An out-of-range update preserves every field. Those choices are implemented in the example. The collection has a fixed size and no host dependencies.

## Reproduce

Run from the checkout root with .NET 10.

~~~sh
dotnet build Experiments/GenericExamples -c Release -m:2 -nr:false -p:NuGetAudit=false
dotnet Experiments/GenericExamples/bin/Release/net10.0/GenericExamples.dll
~~~

Pass `--reference` to run only the independent Give implementation using literal comparisons. The full [suite](Program.cs) checks the same expected values with folded initializers and with local runtime construction. It reads back scalar and package models and runs each with both checked and prepared execution.

The suite also tests service and price edits against a fresh package, text aliases, integer bounds, demand of nested validators and faults, nested racks, forwarding, a two-field product, and invalid open bodies and applications. It relies on ordinary compiler APIs and requires neither a provider nor a privileged collection library.
