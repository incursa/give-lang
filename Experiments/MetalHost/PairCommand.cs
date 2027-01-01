// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Library;

internal static partial class LoopCommand
{
    // Assignments are in record field order. The graph may route either
    // input argument to either field.
    private enum Devices { Cpu, Metal, CpuMetal, MetalCpu }

    private readonly record struct Pair(Answer First, Answer Second)
    {
        internal void Check(Pair other)
        {
            First.Check(other.First);
            Second.Check(other.Second);
        }

        internal void Publish(Stream sink) => sink.Write(Encoding.ASCII.GetBytes(
            $"0,{Convert.ToBase64String(First.Bytes!)},{Convert.ToBase64String(Second.Bytes!)}\n"));
    }

    private sealed class Kernel(ByteBranch branch)
    {
        private readonly RunCpu<byte[]> run = Assembly.Load(branch.EmitCpu()).GetType("Give.Generated.Arrays", true)!
            .GetMethod("Run")!.CreateDelegate<RunCpu<byte[]>>();
        internal readonly Lazy<MetalLoops> Metal = new(branch.EmitMetal);

        internal Answer Cpu(byte[] data)
        {
            if (run([data], out var value) != 0 || value?.Length != data.Length)
                throw new InvalidDataException("Unexpected CPU branch result.");
            return new(0, 0, value);
        }
    }

    private sealed class Branch(Kernel kernel) : IDisposable
    {
        internal Answer Cpu(byte[] input) => kernel.Cpu(input);
        private Session? session;
        internal bool IsOpen => session != null;
        internal Session Gpu => session ?? throw new InvalidOperationException("No device session.");
        internal void Open(int length) => session = new Session(kernel.Metal.Value, length);

        public void Dispose()
        {
            session?.Dispose();
            session = null;
        }
    }

    private sealed class PairHost(Kernel first, Kernel second) : IDisposable
    {
        private readonly Branch a = new(first), b = new(second);
        internal bool Failed { get; private set; }
        private static readonly Devices[] Choices = Enum.GetValues<Devices>();
        private const int Warm = 24, Trials = 7, Review = 96;
        internal const int MinimumRemaining = Warm + Trials + 8;
        private Devices choice;
        private int warmups, untilReview, autoMixed, autoOverlapped;
        private double overhead;
        private int trial = -1;
        private Answer savedA, savedB;
        private long cpuTicks;
        private readonly List<double>[] costs = [[],[],[],[]];
        private readonly List<double>[] overlaps = [[],[],[],[]];

        private void Open(byte[] x, byte[] y)
        {
            a.Open(x.Length);
            b.Open(y.Length);
        }

        public void Dispose()
        {
            a.Dispose();
            b.Dispose();
        }

        internal void Report((long,long) size) => Console.Error.WriteLine(
            $"Pair bytes={size} mixed={autoMixed} overlapped={autoOverlapped} lastChoice={choice}");

        private Pair Execute(Devices devices, byte[] x, byte[] y, bool measure = false, bool serving = false)
        {
            bool left = devices is Devices.Metal or Devices.MetalCpu;
            bool right = devices is Devices.Metal or Devices.CpuMetal;
            bool mixed = left != right;
            long start = Stopwatch.GetTimestamp();
            // Submit before entering the independent CPU branch. Both inputs
            // are immutable and both sessions own their staging resources.
            if (left) a.Gpu.Submit(x);
            if (right) b.Gpu.Submit(y);
            double cpuStart = (measure || serving) && mixed ? Session.HostTime() : 0;
            var one = left ? default : a.Cpu(x);
            var two = right ? default : b.Cpu(y);
            double cpuEnd = (measure || serving) && mixed ? Session.HostTime() : 0;
            // Keep already settled CPU fields if a later device call fails.
            if (!left) savedA = one;
            if (!right) savedB = two;
            double gpuStart = 0, gpuEnd = 0;
            if (left) one = a.Gpu.Join(out gpuStart, out gpuEnd);
            if (right) two = b.Gpu.Join(out gpuStart, out gpuEnd);
            if (measure) costs[(int)devices].Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
            if (mixed)
            {
                double overlap = 1e6 * Math.Max(0, Math.Min(cpuEnd, gpuEnd) - Math.Max(cpuStart, gpuStart));
                if (measure) overlaps[(int)devices].Add(overlap);
                if (serving)
                {
                    autoMixed++;
                    if (overlap > 0) autoOverlapped++;
                }
            }
            return new(one,two);
        }

        private Pair Compare(byte[] x, byte[] y, int round, bool measure)
        {
            int start = round % Choices.Length;
            var results = new Pair[Choices.Length];
            for (int i = 0; i < Choices.Length; i++)
            {
                int k = (start+i) % Choices.Length;
                results[k] = Execute(Choices[k],x,y,measure);
            }
            for (int i = 1; i < results.Length; i++) results[0].Check(results[i]);
            return results[0];
        }

        private static double Median(List<double> values) => values.Order().ElementAt(values.Count/2);

        private Devices Select(double overheadUs, int left)
        {
            var baseline = costs[0];
            double cpu = Median(baseline), best = cpu;
            var winner = Devices.Cpu;
            foreach (var candidate in Choices.Skip(1))
            {
                var times = costs[(int)candidate];
                double us = Median(times);
                int wins = times.Zip(baseline).Count(pair => pair.First < pair.Second);
                if (us < best && us < cpu * 0.95 && 3*wins >= 2*times.Count &&
                    (cpu-us)*left > overheadUs)
                    (winner,best) = (candidate,us);
            }
            return winner;
        }

        internal void Bench(byte[] x, byte[] y)
        {
            Open(x,y);
            for (int i = 0; i < 32; i++) Execute(Devices.Cpu,x,y);
            for (int i = 0; i < 4; i++) Compare(x,y,i,false);
            for (int i = 0; i < 31; i++) Compare(x,y,i,true);
            Console.WriteLine(JsonSerializer.Serialize(new {
                inputBytes = new[]{ x.Length, y.Length }, steadyChoice = Select(0,1).ToString(),
                measurements = Choices.Select(d => new {
                    devices = d.ToString(), medianUs = Median(costs[(int)d]), wallUs = costs[(int)d],
                    overlapUs = overlaps[(int)d]
                })
            }));
        }

        internal Pair Next(string mode, byte[] x, byte[] y, int remaining)
        {
            if (mode == "cpu") return Execute(Devices.Cpu,x,y);
            if (mode != "auto")
            {
                Open(x,y);
                return mode == "gpu" ? Execute(Devices.Metal,x,y) : Compare(x,y,0,false);
            }
            savedA = savedB = default;
            try
            {
                if (warmups < Warm)
                {
                    long start = Stopwatch.GetTimestamp();
                    var answer = Execute(Devices.Cpu,x,y);
                    if (++warmups > 1) cpuTicks += Stopwatch.GetTimestamp()-start;
                    return answer;
                }
                if (trial < 0 && untilReview == 0 && remaining >= Trials+8 &&
                    (a.IsOpen || cpuTicks / (Warm - 1.0) * remaining > Stopwatch.Frequency * 0.1))
                {
                    long start = Stopwatch.GetTimestamp();
                    if (!a.IsOpen) Open(x,y);
                    var checkedPair = Compare(x,y,0,false);
                    overhead = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                    trial = 0;
                    return checkedPair;
                }
                if (trial >= 0)
                {
                    long start = Stopwatch.GetTimestamp();
                    var answer = Compare(x,y,trial,true);
                    overhead += Stopwatch.GetElapsedTime(start).TotalMicroseconds - costs[0][trial];
                    if (++trial == Trials)
                    {
                        choice = Select(overhead,remaining);
                        Console.Error.WriteLine($"Pair fieldBytes=({x.Length},{y.Length}) choice={choice} extraUs={overhead:F1} remaining={remaining}");
                        foreach (var list in costs.Concat(overlaps)) list.Clear();
                        trial = -1;
                        untilReview = Review;
                    }
                    return answer;
                }
                if (untilReview > 0) untilReview--;
                return Execute(choice,x,y,serving:true);
            }
            catch (Exception e) when (e is NotSupportedException or DllNotFoundException
                or EntryPointNotFoundException or BadImageFormatException)
            {
                Dispose();
                Failed = true;
                Console.Error.WriteLine($"Metal disabled for this run. {e.Message}");
                choice = Devices.Cpu;
                return new(savedA.Bytes != null ? savedA : a.Cpu(x), savedB.Bytes != null ? savedB : b.Cpu(y));
            }
        }
    }

    internal static int RunPair(string[] args)
    {
        string mode = args[0];
        if ((mode is not ("auto" or "explain") && args.Length != 6) || (args.Length & 1) != 0)
            throw new InvalidDataException("Expected complete input pairs.");
        var tree = GiveProject.LoadStandalone(args[3]);
        var package = new GivePackage([tree.SourceText], recordEntries:[args[2]]).Model;
        var (first,second) = ByteBranch.Split(package);
        var log = mode == "explain" ? Console.Out : Console.Error;
        log.WriteLine($"Independent fields use input {first.Input} ({first.Passes} passes), input {second.Input} ({second.Passes} passes)");
        if (mode == "explain") return 0;
        var a = new Kernel(first);
        var b = new Kernel(second);
        using var direct = new PairHost(a,b);
        using var sink = Output();
        var lengths = args[4..].Select(path => new FileInfo(path).Length).ToArray();
        var pairs = Enumerable.Range(0,lengths.Length/2).Select(i => (lengths[i*2],lengths[i*2+1])).ToArray();
        var remaining = pairs.CountBy(pair => pair).ToDictionary();
        // Share compiled code but never the learned winner or staging buffers
        // between input shapes. Encountering another size still works on CPU.
        const int maxShapes = 4;
        var histories = new Dictionary<(long,long), PairHost>();
        bool enabled = OperatingSystem.IsMacOS() &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "libGiveMetal.dylib"));
        try
        {
            for (int i = 4; i < args.Length; i += 2)
            {
                byte[][] data = [Read(args[i]), Read(args[i+1])];
                var x = data[first.Input];
                var y = data[second.Input];
                var expected = pairs[(i-4)/2];
                int left = --remaining[expected];
                if (mode == "bench") direct.Bench(x,y);
                else if (mode != "auto") direct.Next(mode,x,y,left).Publish(sink);
                else
                {
                    PairHost? host = null;
                    if (enabled && x.Length != 0 && y.Length != 0 &&
                        expected == (data[0].LongLength,data[1].LongLength) &&
                        !histories.TryGetValue(expected, out host) &&
                        histories.Count < maxShapes && left >= PairHost.MinimumRemaining)
                        histories.Add(expected, host = new PairHost(a,b));
                    if (host == null) direct.Next("cpu",x,y,left).Publish(sink);
                    else
                    {
                        var result = host.Next("auto",x,y,left);
                        if (host.Failed) enabled = false;
                        result.Publish(sink);
                    }
                }
            }
            if (mode == "auto")
            {
                if (!enabled) Console.Error.WriteLine("Metal unavailable. Using CPU.");
                if (histories.Count == 0) Console.Error.WriteLine("Pair mixed=0 overlapped=0 lastChoice=Cpu");
                foreach (var (size,host) in histories) host.Report(size);
            }
            return 0;
        }
        finally
        {
            foreach (var host in histories.Values) host.Dispose();
        }
    }
}
