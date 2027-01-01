// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;

internal static partial class LoopCommand
{
    private delegate int RunCpu<T>(byte[][] inputs, out T value);
    private delegate int RunScheduled<T>(byte[][] inputs, out T value, int workers, long[]? trace);
    private readonly record struct Answer(int Status, int Value, byte[]? Bytes)
    {
        internal void Check(Answer other)
        {
            if (Status != other.Status || Value != other.Value || (Bytes == null) != (other.Bytes == null)
                || !Bytes.AsSpan().SequenceEqual(other.Bytes))
                throw new InvalidDataException($"CPU and Metal disagree (status {Status}/{other.Status}, value {Value}/{other.Value}).");
        }
    }

    internal static int Run(string[] args)
    {
        string mode = args[0];
        var tree = GiveProject.LoadStandalone(args[2]);
        var package = new GivePackage([tree.SourceText]).Model;
        if (package.Exports is not [var name] || package.Analyze(name) is not { Inputs: ["bytes"], Output: "int" or "bytes" } entry ||
            !entry.Requirements.IsEmpty)
            throw new InvalidDataException("Expected a single pure bytes to int or bytes entry.");
        bool transform = entry.Output == "bytes";
        if (transform && GroupedRows.Candidate(package)) return Grouped(package, mode, args[3..]);
        if (mode is "explain" or "msl")
        {
            var emitted = MetalLoops.Emit(package);
            Console.WriteLine(mode == "msl" ? emitted.Source : emitted.Decision);
            return 0;
        }
        if (mode == "auto") return Automatic(package, transform, args[3..]);

        var input = Read(args[3]);
        byte[][] buffers = [input];
        Func<Answer>? cpu = null, single = null;
        if (mode != "gpu")
        {
            var baseline = CompileCpu(package, transform);
            cpu = () => baseline.Run(buffers);
            if (baseline.Single != null) single = () => baseline.Single(buffers);
        }

        Answer result;
        if (mode == "cpu") result = cpu!();
        else
        {
            var plan = MetalLoops.Emit(package);
            Console.Error.WriteLine(plan.Decision);
            using var gpu = new Session(plan, input.Length);
            if (mode == "bench")
            {
                var separate = new List<Session>();
                try
                {
                    if (plan.NeighborhoodPasses > 1)
                        for (int i = 0; i < plan.NeighborhoodPasses; i++)
                            separate.Add(new Session(plan, input.Length, i));
                    return Measure(cpu!, single, gpu, name, input, separate);
                }
                finally
                {
                    foreach (var session in separate) session.Dispose();
                }
            }
            result = gpu.Invoke(input);
            if (mode == "compare")
            {
                cpu!().Check(result);
                Console.Error.WriteLine("CIL and Metal matched");
            }
        }
        using var sink = Output();
        Write(sink, result, transform);
        return 0;
    }

    private static (Func<byte[][],Answer> Run, Func<byte[][],Answer>? Single, Guid Image) CompileCpu(EntryPackage package, bool transform)
    {
        var type = Assembly.Load(Cil.EmitArrays(package)).GetType("Give.Generated.Arrays", true)!;
        var run = type.GetMethod("Run")!;
        var scheduled = type.GetMethod("RunScheduled");
        if (transform)
        {
            var auto = run.CreateDelegate<RunCpu<byte[]>>();
            var fixedRun = scheduled!.CreateDelegate<RunScheduled<byte[]>>();
            return (x => new(auto(x, out var data), 0, data),
                    x => new(fixedRun(x, out var data, 1, null), 0, data), type.Module.ModuleVersionId);
        }
        var sum = run.CreateDelegate<RunCpu<int>>();
        var one = scheduled?.CreateDelegate<RunScheduled<int>>();
        return (x => new(sum(x, out int value), value, null),
                one == null ? null : x => new(one(x, out int value, 1, null), value, null), type.Module.ModuleVersionId);
    }

    private static byte[] Read(string path)
    {
        using var file = File.OpenRead(path);
        long length = file.Length;
        if (length > Monad.Runtime.Library.MaxUnits)
            throw new InvalidDataException("At most 1,048,576 input bytes.");
        var input = new byte[length];
        file.ReadExactly(input);
        return input;
    }

    private static Stream Output() => OperatingSystem.IsWindows() ? Console.OpenStandardOutput() : new UnixOutput(1);

    private static void Write(Stream sink, Answer result, bool transform)
    {
        string valueText = transform ? Convert.ToBase64String(result.Bytes ?? []) : result.Value.ToString();
        sink.Write(Encoding.ASCII.GetBytes($"{result.Status},{valueText}\n"));
    }

    private interface ILoopDevice : IDisposable
    {
        Answer Invoke(byte[] data);
        double Microseconds { get; }
    }

    private sealed class Session : ILoopDevice
    {
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_loop_open")]
        private static extern IntPtr Open([MarshalAs(UnmanagedType.LPUTF8Str)] string source, int count, int transform);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_neighborhood_open")]
        private static extern IntPtr OpenNeighborhood([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
            int count, int first, int stages);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_loop_run")]
        private static extern int Dispatch(IntPtr handle, [In] byte[] input, [Out] byte[]? output, int count,
            [Out] int[] result, out double seconds);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_loop_begin")]
        private static extern int Begin(IntPtr handle, [In] byte[] input, int count);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_loop_finish")]
        private static extern int Finish(IntPtr handle, [Out] byte[] output, int count,
            [Out] int[] result, out double start, out double end);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_host_time")]
        internal static extern double HostTime();

        [DllImport("libGiveMetal.dylib", EntryPoint = "give_graph_run")]
        private static extern int GraphRun(IntPtr handle, IntPtr parent, [In] byte[]? input,
            int count, long ticket, [Out] int[] result, out double start, out double end);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_graph_read")]
        private static extern int GraphRead(IntPtr handle, long ticket, [In, Out] byte[] data, int count, int compare);

        internal int Length => length;

        internal void Produce(long ticket, Session? parent, byte[]? input, out double start, out double end)
        {
            if (!transform || (parent == null ? input?.Length != length :
                parent.length != length || parent.handle == IntPtr.Zero || input != null))
                throw new InvalidDataException("Invalid graph source.");
            int code = GraphRun(handle, parent?.handle ?? IntPtr.Zero, input, length, ticket, control, out start, out end);
            if (code < 0) throw new InvalidDataException("Invalid or expired device edge.");
            if (code != 0) throw new NotSupportedException("Metal graph execution failed.");
            if (control[0] != 0 || control[1] != 0)
                throw new InvalidDataException("Unexpected failure in proved byte graph.");
        }

        // Reused only by the single Metal lane. Inputs stay pinned until
        // the synchronous bridge has copied and consumed the whole group.
        internal sealed class Submission
        {
            internal const int Limit = 8;
            [StructLayout(LayoutKind.Sequential)]
            private struct Step
            {
                internal IntPtr Handle, Parent, Input;
                internal int Length;
            }

            [DllImport("libGiveMetal.dylib", EntryPoint = "give_graph_batch")]
            private static extern int GraphBatch([In] Step[] steps, int size, long ticket,
                out double start, out double end);

            private readonly Step[] steps = new Step[Limit];
            private readonly GCHandle[] pins = new GCHandle[Limit];

            internal void Add(int index, Session target, Session? parent, byte[]? input)
            {
                if (parent == null)
                {
                    if (input == null || input.Length != target.length)
                        throw new InvalidDataException("Invalid command input.");
                    pins[index] = GCHandle.Alloc(input, GCHandleType.Pinned);
                }
                steps[index] = new Step { Handle = target.handle, Parent = parent?.handle ?? IntPtr.Zero,
                    Input = pins[index].IsAllocated ? pins[index].AddrOfPinnedObject() : IntPtr.Zero,
                    Length = target.length };
            }

            internal void Run(int size, long ticket, out double start, out double end)
            {
                int code = GraphBatch(steps, size, ticket, out start, out end);
                if (code < 0) throw new InvalidDataException("Invalid Metal command group or result.");
                if (code != 0) throw new NotSupportedException("Metal graph submission failed.");
            }

            internal void Release()
            {
                for (int i = 0; i < Limit; i++)
                    if (pins[i].IsAllocated) pins[i].Free();
            }
        }

        internal byte[] Materialize(long ticket)
        {
            var bytes = new byte[length];
            if (GraphRead(handle, ticket, bytes, length, 0) != 0)
                throw new InvalidDataException("Invalid or expired device output.");
            return bytes;
        }

        internal bool Matches(long ticket, byte[] expected) =>
            expected.Length == length && GraphRead(handle, ticket, expected, length, 1) == 0;

        internal void Submit(byte[] input)
        {
            if (!transform || input.Length != length) throw new InvalidDataException("Invalid branch input.");
            if (Begin(handle, input, length) != 0) throw new NotSupportedException("Metal submission failed.");
        }

        internal Answer Join(out double start, out double end)
        {
            byte[] output = new byte[length];
            if (Finish(handle, output, length, control, out start, out end) != 0)
                throw new NotSupportedException("Metal completion failed.");
            if (control[0] != 0 || control[1] != 0)
                throw new InvalidDataException("Unexpected failure in proved byte branch.");
            return new(0, 0, output);
        }

        [DllImport("libGiveMetal.dylib", EntryPoint = "give_loop_close")]
        private static extern void Close(IntPtr handle);
        private IntPtr handle;
        private readonly int length;
        private readonly int[] control = new int[2];
        private readonly bool transform;
        public double Microseconds { get; private set; }

        internal Session(MetalLoops plan, int size, int? stage = null)
        {
            if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Metal requires macOS.");
            length = size;
            transform = plan.ByteOutput;
            handle = plan.NeighborhoodPasses == 0
                ? Open(plan.Source, size, transform ? 1 : 0)
                : OpenNeighborhood(plan.Source, size, stage ?? 0, stage.HasValue ? 1 : plan.NeighborhoodPasses);
            if (handle == IntPtr.Zero) throw new NotSupportedException("Cannot prepare Metal loop pipelines.");
        }

        public Answer Invoke(byte[] data)
        {
            if (data.Length != length) throw new InvalidDataException("Inconsistent pass extent.");
            byte[]? output = transform ? new byte[length] : null;
            if (Dispatch(handle, data, output, length, control, out double seconds) != 0)
                throw new NotSupportedException("Metal loop dispatch failed.");
            Microseconds = seconds * 1e6;
            int code = control[0];
            if (transform)
            {
                if (control[1] != 0 || code != 0 && ((code & 3) is not (1 or 2) ||
                    code >> 2 < 1 || code >> 2 > length))
                    throw new InvalidDataException("Invalid transform status.");
                return new(code & 3, 0, code == 0 ? output : null);
            }
            if (code != 0 && (code != 5 || control[1] != 0)) throw new InvalidDataException("Invalid reduction status.");
            return new(code, control[1], null);
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) Close(handle);
            handle = IntPtr.Zero;
        }
    }

    private static int Measure(Func<Answer> cpu, Func<Answer>? single, ILoopDevice gpu, string name, byte[] input, List<Session> separate, double? setupUs = null)
    {
        Answer Separate()
        {
            var result = new Answer(0, 0, input);
            foreach (var stage in separate)
            {
                result = stage.Invoke(result.Bytes!);
                if (result.Status != 0) break;
            }
            return result;
        }
        const int rounds = 30;
        var expected = cpu();
        if (expected.Status != 0) throw new InvalidDataException($"Cannot time a failed call ({expected.Status}).");
        for (int i = 0; i < 52; i++) expected.Check(cpu());
        double firstUs = 0;
        for (int i = 0; i < 6; ++i)
        {
            if (single != null) expected.Check(single());
            long start = Stopwatch.GetTimestamp();
            var warm = gpu.Invoke(input);
            if (i == 0) firstUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            expected.Check(warm);
            if (separate.Count != 0) expected.Check(Separate());
        }
        var calls = new List<(string Name, Func<Answer> Run)> { ("cpu", cpu), ("metal", () => gpu.Invoke(input)) };
        if (separate.Count != 0) calls.Add(("separate", Separate));
        if (single != null) calls.Add(("single", single));
        var samples = calls.ToDictionary(c => c.Name, c => new double[rounds]);
        samples.Add("deviceInterval", new double[rounds]);
        if (gpu is GroupSession batch)
        {
            // Also measure repeated requests without interleaving CPU work.
            // Independent dispatch, drain, validation and output on each call.
            samples["staging"] = new double[rounds];
            samples["consecutive"] = new double[rounds];
            samples["consecutiveDevice"] = new double[rounds];
            samples["consecutiveStaging"] = new double[rounds];
            for (int i = 0; i < rounds; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                var actual = batch.Invoke(input);
                samples["consecutive"][i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                samples["consecutiveDevice"][i] = batch.Microseconds;
                samples["consecutiveStaging"][i] = batch.StagingUs;
                expected.Check(actual);
            }
        }
        for (int i = 0; i < rounds; ++i)
            for (int j = 0; j < calls.Count; ++j)
            {
                var call = calls[(i + j) % calls.Count];
                long start = Stopwatch.GetTimestamp();
                var actual = call.Run();
                long elapsed = Stopwatch.GetTimestamp() - start;
                samples[call.Name][i] = elapsed * 1e6 / Stopwatch.Frequency;
                if (call.Name == "metal")
                {
                    samples["deviceInterval"][i] = gpu.Microseconds;
                    if (gpu is GroupSession grouped) samples["staging"][i] = grouped.StagingUs;
                }
                expected.Check(actual);
            }
        if (setupUs.HasValue)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { name, length = input.Length, rounds,
                processors = Environment.ProcessorCount, setupUs, firstUs, microseconds = samples }));
            return 0;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { name, length = input.Length, rounds, processors = Environment.ProcessorCount,
            microseconds = samples }));
        return 0;
    }
}
