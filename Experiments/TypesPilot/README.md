# Consume a local Incursa.Types build

This optional test uses an existing Incursa.Types.dll without rebuilding, copying source from, or modifying its repository. On a machine with that library and the .NET 10 SDK, set the absolute path to the assembly and run from the MonadSharp checkout.

```sh
export INCURSA_TYPES="$(cd ../types && pwd)/Incursa.Types/bin/Debug/net8.0/Incursa.Types.dll"
sh Experiments/TypesPilot/run.sh
sh Experiments/TypesPilot/run.sh route USA US ca CAN JP
sh Experiments/TypesPilot/run.sh sheet KWD 1299 USA US ca CAN JP
```

[Consumer.csproj](Consumer/Consumer.csproj) builds [Route.msf](Rules/Route.msf) during a normal SDK build. The C# caller passes two adapters from [Program.cs](Consumer/Program.cs). CountryCodes calls Incursa.CountryCode on each trimmed destination. The library removes duplicates after normalization, preserving the first occurrence. Charge reads Incursa.CurrencyCode.MinorUnit and formats an integer in minor units using decimal arithmetic. The example expects currency metadata with zero to four fractional digits. It rejects other scales and does no currency conversion. Route-only output skips the charge callback.

The final example prints KWD 1.299 followed by US, CA and JP on separate lines. The tests also cover Japanese yen, US dollars, malformed domain values, a skipped throwing callback and signed integer limits. The domain structs stay in C#. The compiler sees only the declared text, lines and integer signatures. The external assembly is not bundled with the preview.
