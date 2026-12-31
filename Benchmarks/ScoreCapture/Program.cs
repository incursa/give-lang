using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Monad.Runtime;

if (args.Length != 3 || !int.TryParse(args[0], out int size) || size is < 4 or > 12
    || !int.TryParse(args[1], out int cutoff) || cutoff is < 1 or > 3
    || !int.TryParse(args[2], out int workers) || workers is < 1 or > 256)
    return 2;

using var budget = CpuExecution.Limit(workers);
long start = Stopwatch.GetTimestamp();
PrefixReport result = Monad.Generated.PrefixSearch.Run(size, size, cutoff, workers, default);
long ticks = Stopwatch.GetTimestamp() - start;

using var writer = new Utf8JsonWriter(Console.OpenStandardOutput());
writer.WriteStartObject();
writer.WriteString("runtime", Environment.Version.ToString());
writer.WriteBoolean("dynamicCode", RuntimeFeature.IsDynamicCodeSupported);
writer.WriteNumber("processors", Environment.ProcessorCount);
writer.WriteNumber("size", size);
writer.WriteNumber("cutoff", cutoff);
writer.WriteNumber("workers", workers);
writer.WriteNumber("ticks", ticks);
writer.WriteNumber("frequency", Stopwatch.Frequency);
writer.WriteNumber("solutions", result.Solutions);
writer.WriteNumber("candidates", result.Candidates);
writer.WriteNumber("pairs", result.Pairs);
writer.WriteNumber("rejected", result.Rejected);
writer.WriteNumber("frontier", result.Frontier);
writer.WriteNumber("mapThreads", result.MapThreads);
writer.WriteEndObject();
return 0;
