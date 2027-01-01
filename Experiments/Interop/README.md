# Call a compiled shipping library from C#

Run from the repository root with the .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/Interop/run.sh
```

Each run builds [Shipping.msproj.json](Shipping/Shipping.msproj.json) into a fresh directory under `tmp/interop/`. The script prints that directory and passes it to [Dispatch.csproj](Consumer/Dispatch.csproj) as `ShippingDir`. With no arguments, Dispatch runs its [checks](Consumer/Checks.cs) and prints two orders.

| Units | Supplier rate | Total | Cartons of six |
| --- | --- | --- | --- |
| 4 | `pending` | 48 credits | 1 |
| 10 | `13` | 140 credits | 2 |

Both routes contain two stops, München and 東京. After trimming and deduplication, the manifest takes 15 UTF-8 bytes including one LF separator.

For an offline copy, run `python3 Experiments/Interop/package.py` to create `tmp/Shipping.zip`.
Add `--quotes` for `tmp/Quotes.zip`. Both archives include `LICENSE`, `NOTICE` and
`Unicode-LICENSE.txt`. Keep these files with `Monad.Runtime.dll`, which embeds the Unicode data.

## Try another order

Reuse the built consumer without recompiling. Pass a nonnegative unit count, a supplier rate and one or more single-line destinations.

```sh
app=Experiments/Interop/Consumer/bin/Release/net10.0/Dispatch.dll
dotnet "$app" 4 pending " München " "東京" München
dotnet "$app" 11 14 Oslo Zürich
dotnet "$app" 10 pending Oslo
```

The first order uses retail pricing and never parses its rate. The second costs 165 credits and needs two cartons. The last command deliberately exits with code 2 because the bulk branch needs a canonical signed decimal rate. Missing arguments or an invalid unit count exit with code 1.

## Use the DLL in another .NET 10 project

Start with an empty directory. Copy **`Shipping.dll` and `Monad.Runtime.dll` from the same build** into a `lib` subdirectory. For IntelliSense, keep the optional `Shipping.xml` next to `Shipping.dll`. The library compiler generates it from adjacent `///` summaries on exported functions. The optional `api.json` records signatures, source locations and file hashes.

Save this complete project as `QuoteDemo.csproj` beside the `lib` directory.

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Shipping">
      <HintPath>lib/Shipping.dll</HintPath>
      <Private>true</Private>
    </Reference>
    <Reference Include="Monad.Runtime">
      <HintPath>lib/Monad.Runtime.dll</HintPath>
      <Private>true</Private>
    </Reference>
  </ItemGroup>
</Project>
```

Save `Program.cs` in the same directory. The C# compiler checks the exported signatures and parameter names.

```csharp
using Acme;

int price = Shipping.Price(rate: "13", units: 10);
int cartons = Shipping.Cartons(10, 6);
string[] stops = Shipping.Destinations([" München ", "東京", "", "München"]);
byte[] bytes = Shipping.Manifest(reuse: 0, saved: [], labels: stops);
string route = Shipping.ReadManifest(bytes);
System.Console.WriteLine($"{price} credits, {cartons} cartons\n{route}");
```

Run and publish from that directory.

```sh
dotnet run -c Release --project QuoteDemo.csproj
dotnet publish -c Release QuoteDemo.csproj -o publish
dotnet publish/QuoteDemo.dll
```

Both executions print the same three lines.

```text
140 credits, 2 cartons
München
東京
```

Deploy the whole `publish` directory to a machine with the .NET 10 runtime. The two file references travel with the C# application. Neither the MonadSharp compiler nor the `.msf` sources are required at runtime. Rebuild the consumer with the matching DLL pair when the library changes.

## What crosses the boundary

- [Quote.msf](Shipping/Quote.msf) declares a call to [BulkPrice](Shipping/Rates.msf) before choosing retail or bulk pricing. Only the bulk branch needs the helper's value. The project exports five methods on `Acme.Shipping`. The helper stays private to the library source.
- `Price` uses a retail rate of 12 below ten units. At ten or more it adds one handling credit to the supplier rate per unit. `Cartons` rounds up using quotient and remainder. Its inputs assume nonnegative units and positive capacity. Zero capacity fails. Signed 32-bit arithmetic wraps on overflow, so these examples are illustrative whole-credit calculations.
- [Manifest.msf](Shipping/Manifest.msf) trims labels, drops empty entries and keeps the first occurrence of each distinct destination in order. The manifest contains UTF-8 text with LF separators. A nonzero `reuse` returns an independent copy of the saved bytes.
- Public parameters must be valid even when their values are unused. Null references, malformed Unicode and invalid active conversions throw `InvalidDataException`. Both array types are copied at the library boundary.
