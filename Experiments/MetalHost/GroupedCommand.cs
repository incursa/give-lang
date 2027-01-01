// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using Monad.Computation;
using Monad.MetalHost;

internal static partial class LoopCommand
{
    private static int Grouped(EntryPackage package, string mode, string[] paths)
    {
        var proof = new GroupedRows(package);
        string decision = $"grouped rows, stride={proof.Stride}, keys={proof.Groups}, " +
            $"fields={string.Join(',', proof.Fields.Select(f => f.Operation))}, maxRows={proof.MaximumRows}";
        if (mode is "msl" or "explain")
        {
            Console.WriteLine(mode == "msl" ? GroupedMetal.Emit(proof, true) : decision);
            return 0;
        }
        if (mode == "auto") return Automatic(package, true, paths, proof);
        var data = Read(paths.Single());
        if (mode == "bench")
        {
            var baseline = CompileCpu(package, true);
            byte[][] buffers = [data];
            long start = Stopwatch.GetTimestamp();
            using var gpu = new GroupSession(proof, data.Length);
            double setupUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            return Measure(() => baseline.Run(buffers), () => baseline.Single!(buffers),
                gpu, package.Exports.Single(), data, [], setupUs);
        }
        var cpu = mode == "gpu" ? null : CompileCpu(package, true).Run;
        Console.Error.WriteLine(decision);
        Answer result;
        if (mode == "cpu") result = cpu!([data]);
        else if (data.Length % proof.Stride != 0)
        {
            result = new(4, 0, null);
            if (mode == "compare") cpu!([data]).Check(result);
            Console.Error.WriteLine("Contract failed before dispatch.");
        }
        else
        {
            using var gpu = new GroupSession(proof, data.Length);
            result = gpu.Invoke(data);
            if (mode == "compare") cpu!([data]).Check(result);
            Console.Error.WriteLine(mode == "compare" ? "Grouped CIL and Metal matched." : "Grouped Metal completed.");
        }
        using var sink = Output();
        Write(sink, result, true);
        return 0;
    }

    // A single synchronous command at a time, scoped to one approved
    // program and input extent. Revalidate completion before every handoff.
    private sealed class GroupSession : ILoopDevice
    {
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_open")]
        private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string code, int bytes, int rows,
            int groups, int cells, int encoded, out IntPtr handle);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_run")]
        private static extern int Execute(IntPtr handle, [In] byte[] data, int bytes, [Out] int[] table,
            int cells, [Out] byte[] encoded, int length, out double deviceSeconds, out double stagingSeconds);
        [DllImport("libGiveMetal.dylib", EntryPoint = "give_grouped_close")]
        private static extern void Close(IntPtr handle);
        private IntPtr handle;
        private readonly GroupedRows proof;
        private readonly int length, encoded;
        private readonly int[] table;
        public double Microseconds { get; private set; }
        internal double StagingUs { get; private set; }

        internal GroupSession(GroupedRows proof, int length)
        {
            if (proof.Input != null || length < 0 || length % proof.Stride != 0 ||
                length / proof.Stride > proof.MaximumRows)
                throw new InvalidDataException("Expected whole grouped rows within the proved input bound.");
            this.proof = proof;
            this.length = length;
            table = new int[proof.Groups * proof.Fields.Count];
            encoded = proof.Groups * proof.Output.Count;
            string code = GroupedMetal.Emit(proof, true);
            GroupedMetal.Invoke(() => Open(code, length, length / proof.Stride, proof.Groups,
                table.Length, encoded, out handle), default);
        }

        public Answer Invoke(byte[] data)
        {
            if (handle == IntPtr.Zero || data.Length != length)
                throw new InvalidDataException("Invalid grouped session or input extent.");
            var result = new byte[encoded];
            double device = 0, staging = 0;
            GroupedMetal.Invoke(() => Execute(handle, data, length, table, table.Length,
                result, encoded, out device, out staging), default);
            proof.ValidateResult(table, length / proof.Stride);
            Microseconds = device * 1e6;
            StagingUs = staging * 1e6;
            return new(0, 0, result);
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) Close(handle);
            handle = IntPtr.Zero;
        }
    }
}
