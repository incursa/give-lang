# Build the portable .NET preview

Explore the [offline plan viewer](../PlanViewer/) with source-free plan JSON or run `inspect PROJECT [--stream EXPORT]` in the library CLI for source links and compiler decisions. The preview ZIP includes ready-to-open pages under `Plans/`.

The archive includes [StreamPilot](../../Benchmarks/StreamPilot/) and a prebuilt compiler. Run `dotnet run -c Release --project StreamPilot` after extraction to see seven packets pass through four bounded windows.

From the checkout root with Python 3.10+ and the .NET 10 SDK, run `python3 Experiments/Preview/package.py`. The script writes `tmp/MonadSharp-Preview.zip` only after testing a fresh extraction. See the [quick start](QuickStart.md) inside the archive.

The ZIP and the published Host app include `LICENSE`, `NOTICE` and `Unicode-LICENSE.txt`.
The runtime embeds Unicode data. Keep all three files with the runtime.
The standalone conversation page includes the project license and notices under **License and notices**.

The ZIP contains the [grocery pilot](../BatchPilot/README.md), its original compiled library, the [MSBuild import](../BuildIntegration/README.md), the .NET library CLI and the [metadata scanner](../ClrDiscovery/README.md). There are no external package feeds in the extracted project. The compiler runs during build. The published app uses its generated DLL and Monad.Runtime.

The package test runs good and rejected rows, compares callback traces, changes the delivery rule while preserving the original modification time, checks that a type error blocks the next build, repairs the rule and relocates the published app. The restored assembly must match the original bytes on the same toolchain.
