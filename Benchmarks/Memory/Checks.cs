using Monad.Runtime;

namespace MemoryBench;

internal static class Checks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }

    public static void Run()
    {
        byte[] data = [1, 2, 3];
        byte[]? exposed = null;
        byte[] result = Rules.Echo(data, x =>
        {
            exposed = x;
            x[0] = 4;
            return x;
        });
        Require(data[0] == 1 && result[0] == 4, "A provider mutated the caller's input.");
        exposed![0] = 5;
        result[1] = 7;
        Require(result[0] == 4 && exposed[1] == 2 && data[1] == 2, "Provider and result alias.");
        byte[] copy = Library.Validate(data);
        copy[0] = 8;
        Require(data[0] == 1, "Private snapshot aliases input.");
        Reject<InvalidDataException>(() => Rules.Echo(data, _ => null!));
        Reject<InvalidDataException>(() => Rules.Digest(0, new byte[Library.MaxUnits + 1], [], x => x));
        var skipped = Rules.Digest(0, data, data, _ => throw new InvalidOperationException());
        skipped[0] = 9;
        Require(data[0] == 1, "Skipped output aliases input.");

        var owner = new Manifest.Window(2);
        using var input = new MemoryStream(data);
        Reject<InvalidOperationException>(() => owner.Resolve(-1));
        Require(owner.Read(input), "Missing first block.");
        Reject<InvalidOperationException>(() => owner.Read(input));
        Reject<IOException>(() => owner.Emit(i =>
        {
            Reject<InvalidOperationException>(() => owner.Resolve(i + 1));
            Reject<InvalidOperationException>(() => owner.Read(input));
            throw new IOException();
        }));
        Reject<InvalidOperationException>(() => owner.Resolve(0));
        Reject<InvalidOperationException>(() => owner.Emit(owner.Resolve));
        Require(owner.Read(input), "Missing last block.");
        byte[] marker = owner.Emit(_ => throw new InvalidOperationException());
        Require(marker.AsSpan().SequenceEqual(new byte[] { 0 }), "Skipped hash.");
        Reject<InvalidOperationException>(() => owner.Resolve(1));
        Require(!owner.Read(input), "False EOF.");

        foreach (int length in new[] { 0, 1, Manifest.Block - 1, Manifest.Block, Manifest.Block + 1, 2 * Manifest.Block + 3 })
        {
            byte[] source = Kernels.Bytes(length);
            byte[] expected = Manifest.Expected(source);
            foreach (var mode in Enum.GetValues<Manifest.Strategy>())
                Require(Manifest.Build(source, mode).AsSpan().SequenceEqual(expected), $"Invalid {mode} length {length}.");
        }

        foreach (bool indexed in new[] { false, true })
        {
            int calls = 0, bytes = 0;
            for (int i = 0; i < Manifest.Chunks; i++)
            {
                int size = Math.Min(Manifest.Block, Manifest.Length - i * Manifest.Block);
                int enabled = Manifest.Include(i) ? 1 : 0;
                byte[] Count(int length) { calls++; bytes += length; return []; }
                if (indexed) Rules.DigestAt(enabled, i, [], key => Count(key == i ? size : -1));
                else Rules.Digest(enabled, new byte[size], [], block => Count(block.Length));
            }
            Require(calls == Manifest.Included && bytes == Manifest.IncludedBytes, "Incorrect callback volume.");
        }

        using var trace = CallbackTrace.Begin();
        Task<int> Read(int x, CancellationToken token) => Task.FromResult(x);
        Require(Rules.Shared(42, 1, Read, default).Result == 84 && Rules.Shared(42, 0, Read, default).Result == 42,
            "Shared slot arithmetic.");
        Require(trace.Snapshot() is [{ Phase: "start" }, { Phase: "ok" }], "Expected one shared call and no skipped call.");
        var gate = new TaskCompletionSource<int>();
        int starts = 0;
        Task<int> Start(int x, CancellationToken token) { starts++; return gate.Task; }
        var pair = Rules.PairRead(1, 2, Start, default);
        Require(starts == 2 && !pair.IsCompleted, "Both reads must start before waiting.");
        gate.SetResult(3);
        Require(pair.GetAwaiter().GetResult() == 6, "Pair join.");
        Reject<OperationCanceledException>(() => Rules.Shared(42, 1, Start, new(true)).GetAwaiter().GetResult());
        Require(starts == 2, "Canceled call admitted.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Suspend(Task<int>[] reads, bool project, byte[] source, Func<int, CancellationToken, Task<int>> pause)
    {
        for (int i = 0; i < reads.Length; i++)
        {
            reads[i] = project ? Rules.ReadScalar(Library.ByteCount(source), pause, default)
                : Rules.ReadSize(source, pause, default);
            Require(!reads[i].IsCompleted, "Read was not suspended.");
        }
    }

    // Same source kept alive across both variants. Each read admits only a
    // scalar to the provider. Hold all completions to observe live invocation data.
    public static object Retention(bool project)
    {
        const int pending = 12;
        byte[] source = Kernels.Bytes(Library.MaxUnits);
        var gate = new TaskCompletionSource<int>();
        int admitted = 0;
        Task<int> Pause(int size, CancellationToken token)
        {
            Require(size == source.Length, "Provider saw wrong length.");
            admitted++;
            return gate.Task;
        }
        var reads = new Task<int>[pending];
        long before = GC.GetTotalMemory(true);
        Suspend(reads, project, source, Pause);
        Require(admitted == pending, "Missing suspended reads.");
        long paused = GC.GetTotalMemory(true);
        gate.SetResult(1234);
        foreach (var read in reads) Require(read.GetAwaiter().GetResult() == 1234, "Wrong resumed value.");
        long drained = GC.GetTotalMemory(true);
        GC.KeepAlive(source);
        GC.KeepAlive(reads);
        return new { variant = project ? "scalar" : "bytes", pending, admitted,
            snapshotBytes = project ? 0 : pending * source.Length, before, paused, drained, liveDelta = paused - before };
    }
}
