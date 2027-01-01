// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static class Program
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void ResolveBridge()
    {
        // Resolve the optional bridge only beside this tool. Never load a
        // same-named library from the caller's project or a search path.
        NativeLibrary.SetDllImportResolver(typeof(Program).Assembly, (name, assembly, path) =>
            name == "libGiveMetal.dylib"
                ? NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(assembly.Location)
                    ?? throw new DllNotFoundException("Missing Metal host directory."), name))
                : IntPtr.Zero);
    }

    private delegate int Run(long[] row, out long value);
    private const int MaxRows = 65536;

    [DllImport("libGiveMetal.dylib", EntryPoint = "give_dispatch")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern int Dispatch([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [In] long[] inputs, int width, [Out] long[] results, int count);

    private static int Main(string[] args)
    {
        try
        {
            if (args is [_, "--rows", ..])
                return LoopCommand.RunRows(args);
            if (args is ["explain", "--graph", _, _] or
                ["auto" or "cpu" or "gpu" or "compare" or "bench", "--graph", _, _, _, ..])
                return LoopCommand.RunGraph(args);
            if (args is ["explain", "--pair", _, _] or
                ["auto" or "cpu" or "gpu" or "compare" or "bench", "--pair", _, _, _, _, ..])
                return LoopCommand.RunPair(args);
            if (args is ["explain" or "msl", "--bytes", _] or
                ["auto", "--bytes", _, _, ..] or
                ["cpu" or "gpu" or "compare" or "bench", "--bytes", _, _])
                return LoopCommand.Run(args);
            if (args is not ["cpu" or "gpu" or "auto" or "compare" or "msl", _])
                throw new InvalidDataException("Expected Experiments/MetalHost/device cpu|gpu|auto|compare|msl SOURCE.gv");
            var project = GiveProject.Load(args[1]);
            if (project.Profile != "give") throw new InvalidDataException("Expected a Give v3 project.");
            var analysis = project.Analyze();
            foreach (var issue in analysis.Diagnostics)
                Console.Error.WriteLine(project.Tree.SourceText.Format(issue));
            if (!analysis.Diagnostics.IsEmpty) return 1;
            var plan = analysis.Scalar ?? throw new InvalidDataException("Device execution requires a pure numeric scalar plan.");
            if (args[0] == "msl") { Console.Write(NumericMetal.Emit(plan)); return 0; }
            Execute(plan, args[0]);
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or DllNotFoundException or NotSupportedException or EntryPointNotFoundException
            or BadImageFormatException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static void Execute(ScalarPlan plan, string mode)
    {
        Run? cpu = mode == "gpu" ? null :
            Assembly.Load(Cil.EmitNumeric(plan)).GetType("Give.Generated.Numeric", true)!
                .GetMethod("Run")!.CreateDelegate<Run>();

        var leaves = plan.InputLayout?.Leaves ?? (plan.Input == null ? [] : [plan.Input]);
        int width = leaves.Length;
        var cells = new List<long>();
        int count = 0;
        using var stdin = Console.OpenStandardInput();
        foreach (var line in Lines(stdin))
        {
            if (++count > MaxRows) throw new InvalidDataException($"At most {MaxRows} rows per invocation.");
            string[] fields = line.Length == 0 ? [] : line.Split(',');
            if (fields.Length != width)
                throw new InvalidDataException($"Row {count} needs {width} integer cells.");
            for (int i = 0; i < width; i++)
            {
                const NumberStyles style = NumberStyles.AllowLeadingSign;
                if (leaves[i] == "ulong" && ulong.TryParse(fields[i], style, CultureInfo.InvariantCulture, out ulong word))
                    cells.Add(unchecked((long)word));
                else if (leaves[i] != "ulong" && long.TryParse(fields[i], style, CultureInfo.InvariantCulture, out long cell))
                    cells.Add(cell);
                else throw new InvalidDataException($"Invalid {leaves[i]} transport at row {count}, column {i + 1}.");
            }
        }
        if (count == 0) throw new InvalidDataException("Supply one or more CSV rows on stdin.");
        long[] inputs = cells.ToArray(), results = new long[2 * count];
        bool metal = mode != "cpu" && TryMetal(plan, mode, inputs, width, results, count);
        if (metal)
        {
            for (int i = 0; i < count; i++)
            {
                long code = results[2 * i];
                if (code is < 0 or > NumericMetal.VisitLimitStatus || (code != 0 && results[2 * i + 1] != 0))
                    throw new InvalidDataException($"Invalid Metal output at row {i + 1}.");
                if (code == NumericMetal.VisitLimitStatus && mode != "auto")
                    throw new InvalidDataException($"Row {i + 1} exceeded the Metal limit of {NumericMetal.MaxVisits} loop visits.");
            }
        }
        if (cpu != null)
        {
            int cpuRows = 0;
            var row = new long[width];
            for (int i = 0; i < count; i++)
            {
                // A completed Give failure is a result. Only a backend limit
                // can move an individual row to the CPU in automatic mode.
                if (metal && mode == "auto" && results[2 * i] != NumericMetal.VisitLimitStatus) continue;
                Array.Copy(inputs, width * i, row, 0, width);
                int status = cpu(row, out long value);
                cpuRows++;
                if (mode == "compare" && (status != results[2 * i] || value != results[2 * i + 1]))
                    throw new InvalidDataException($"Row {i + 1} disagreed. CIL {status},{value}, Metal {results[2 * i]},{results[2 * i + 1]}.");
                results[2 * i] = status;
                results[2 * i + 1] = value;
            }
            if (metal && mode == "auto" && cpuRows > 0)
                Console.Error.WriteLine($"Metal visit limit. CPU fallback rows={cpuRows}");
            Console.Error.WriteLine(mode == "compare" ? $"CIL and Metal matched rows={count}" : $"CIL rows={cpuRows}");
        }
        // Publish once, outside the retry boundary. Console.WriteLine may
        // silently discard a broken pipe on Unix. Surface even a late failure.
        var output = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            long value = results[2 * i + 1];
            output.Append(results[2 * i]).Append(',');
            if (plan.Output == "ulong") output.Append(unchecked((ulong)value));
            else output.Append(value);
            output.Append('\n');
        }
        using Stream sink = OperatingSystem.IsWindows() ? Console.OpenStandardOutput() : new UnixOutput(1);
        sink.Write(Encoding.ASCII.GetBytes(output.ToString()));
    }

    private static bool TryMetal(ScalarPlan plan, string mode, long[] inputs, int width, long[] results, int count)
    {
        try
        {
            if (!OperatingSystem.IsMacOS())
                throw new PlatformNotSupportedException("Metal execution requires macOS with Apple silicon.");
            string kernel = NumericMetal.Emit(plan);
            if (Dispatch(kernel, inputs, width, results, count) == 0) return true;
            if (mode != "auto") throw new InvalidDataException("Metal dispatch failed. No CPU fallback.");
            Console.Error.WriteLine("Metal dispatch failed. Discarding the private batch and using CIL.");
        }
        catch (Exception e) when (mode == "auto" && e is NotSupportedException or DllNotFoundException
            or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine($"Metal unavailable. Using CIL. {e.Message}");
        }
        Array.Clear(results);
        return false;
    }

    internal static IEnumerable<string> Lines(Stream input)
    {
        byte[] line = new byte[2049], buffer = new byte[8192];
        int length = 0, read;
        while ((read = input.Read(buffer)) > 0)
        {
            for (int i = 0; i < read; i++)
            {
                byte c = buffer[i];
                if (c == 10)
                {
                    if (length > 0 && line[length - 1] == 13) length--;
                    yield return Decode();
                    length = 0;
                }
                else if (length < line.Length && c != 0 && c < 128) line[length++] = c;
                else throw new InvalidDataException("Expected ASCII CSV lines up to 2048 bytes.");
            }
        }
        if (length != 0) yield return Decode();
        string Decode() => length <= 2048 ? Encoding.ASCII.GetString(line, 0, length)
            : throw new InvalidDataException("Maximum row length is 2048 bytes.");
    }
}
