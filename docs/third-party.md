# Third-party sources and notices

The original Give code uses the [Apache License, Version 2.0](../LICENSE).
The [project notice](../NOTICE) lists the attributions. Other code and data
retain their own terms. When copying an example or packaging a tool, include
the applicable licenses and notices.

## Incursa.Types adaptations

The C# reference at revision `d6ce1c8392aa76149374b08d9cdb97c66d5f2084`
uses Apache-2.0. The [project notice](../NOTICE) carries its attribution.
The Give implementations translate selected operations and change the
representation of the values they process.

- [FastId](../examples/fastid/README.md#what-the-translation-covers) ports
  encoding, decoding and parsing. The [comparison](../Experiments/FastId/compare.py)
  reads the original C# implementation from a separate checkout.
- [VirtualPath](../Experiments/IncursaCompatibility/README.md#source-and-independent-oracle)
  covers slash-separated paths and Unix file names.
- [Calendar shifts](../Experiments/IncursaCompatibility/CalendarShift/README.md#reference-provenance)
  apply calendar-relative durations. The [calendar library](../Experiments/TypesBcl/README.md)
  covers a subset of month and fixed-duration operations.
- [Money, Percentage and Period](../Experiments/IncursaTypes/README.md)
  use fixed-width values for money, ratios and time intervals.

## Data and examples in this checkout

| Material | Source and notice |
| --- | --- |
| [Console property ranges](../Experiments/ConsolePortable/unicode17.json) | The [Console generator](../Experiments/ConsolePortable/README.md) reads Unicode 17 data from ICU 78. The [WebAssembly compiler update](../Experiments/SelfHosting/WasmCompiler/UpdateConsoleText.ps1) embeds the ranges in Give source. Include the [Unicode notice](../Experiments/ConsolePortable/Unicode-LICENSE.txt) with copies or in accompanying documentation. |
| [Character classes](../Experiments/TypesBcl/Characters/ClassRanges.gv) | The [range generator](../Experiments/TypesBcl/Characters/generate_ranges.py) produces the packed Unicode 17 table. Keep the [Unicode notice](../Experiments/ConsolePortable/Unicode-LICENSE.txt) with it. |
| [Bitset intersection](../examples/bitset/README.md) | The example follows Anomaly's BVR-41 workload. Keep the [MIT notice](../examples/bitset/LICENSE-Anomaly.txt) with the example. |
| [Duplicate file grouping](../Benchmarks/Fclones/README.md) | The benchmark implements a subset of fclones. The guide identifies the upstream revision and links to the [MIT notice](../Benchmarks/Fclones/LICENSE.fclones). |

## Editor artwork

The [editor icon](../Experiments/Editor/client/icon.png) is Incursa’s original
128 px Rio package icon, used unchanged to identify the publisher. The
[Apache license](../LICENSE) covers the original code. Section 6 limits
the use of trademarks. Ask Incursa before using the mark to brand another
product.

## What goes in a package

Keep the root license and notice with Give. Check the distribution itself,
including copies inside nested packages. A link to the source checkout alone
doesn't give an offline recipient the texts.

| Distribution | Additional material and checks |
| --- | --- |
| [Editor extension](../Experiments/Editor/README.md) | The [VSIX check](../Experiments/Editor/vsix_notices.py) reads the manifest, license, notice, icon, both Unicode copies and the notices belonging to each bundled npm dependency. |
| [Browser compiler](../Experiments/BrowserWasm/README.md) and [playground](../Experiments/PlaygroundPackage/README.md) | Keep the Unicode notice with the compiler. The self-contained compiler page includes the texts in the HTML. |
| [Offline kits](../Experiments/OfflineKit/README.md) | Keep the .NET distribution notices, Unicode notice and the bitset example's MIT notice. The native compiler and Workbench add notices for their own toolchains. |
| [Preview](../Experiments/Preview/README.md) and [C# samples](../Experiments/Interop/README.md) | Include the Unicode notice with the runtime. The standalone conversation page includes the project terms. |

## Additional inputs

The [editor client](../Experiments/Editor/client/package-lock.json) and
[browser verification tools](../Experiments/BrowserCompilerVerification/package-lock.json)
have separate dependency lists. Check the files that actually go into a package,
including runtime libraries, generated tables and host code. Carry the applicable
notices into the package or its documentation.

The [benchmark guide](../Benchmarks/README.md) distinguishes generated inputs
from external reference programs and datasets. For example, the
[BOTS guide](../Benchmarks/BOTS/README.md) covers locally built references.
The [Task Bench authors](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/README.md)
ask anyone using their benchmark to contact them before publishing results.
