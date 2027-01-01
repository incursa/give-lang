// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Runtime;

namespace LineChecks;

internal static partial class Program
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Validate()
    {
        using var input = new Fragments([], 1);
        long[] Unexpected(byte[] _, CancellationToken token) => throw new InvalidOperationException("Unexpected callback");
        const int max = 1 << 20;
        foreach (var (bins, workers, bytes) in new[]
        {
            (0, 1, 1), (65537, 1, 1), (1, 0, 1), (1, 65, 1), (1, 1, 0), (1, 1, max + 1)
        }) Throws<ArgumentOutOfRangeException>(() => LineReduction.Run(input, bins, Unexpected, workers, bytes));
        Throws<ArgumentNullException>(() => LineReduction.Run(null!, 1, Unexpected));
        Throws<ArgumentNullException>(() => LineReduction.Run(input, 1, null!));
        var stopped = new CancellationToken(true);
        var cancel = Throws<OperationCanceledException>(() => LineReduction.Run(input, 1, Unexpected, token: stopped));
        Check(cancel.CancellationToken == stopped && input.Reads == 0, "Validation or cancellation advanced input");
        var empty = LineReduction.Run(input, 65536, Unexpected, 64, max);
        Check(!input.Closed && empty.Length == 65536 && empty.All(x => x == 0), "Invalid empty reduction");

        foreach (long[]? invalid in new long[]?[] { null, [], [1, 2] })
        {
            using var source = new Fragments([10], 1);
            Throws<InvalidDataException>(() => LineReduction.Run(source, 1, (_, _) => invalid!));
            Check(!source.Closed, "Result validation closed the source");
        }
    }

    private static void Arithmetic()
    {
        // Intermediate overflow is observable even if the mathematical sum fits.
        static long Sum(int workers, params long[] values)
        {
            using var stream = new Fragments("a\nb\nc\n"u8.ToArray(), 1);
            return LineReduction.Run(stream, 1, (b, _) => [values[b[0] - 'a']], workers, 2)[0];
        }

        foreach (int workers in new[] { 1, 2, 3 })
        {
            Check(Sum(workers, long.MaxValue, -1, 1) == long.MaxValue, "Lost signed precision");
            Check(Sum(workers, long.MinValue, 1, -1) == long.MinValue, "Lost negative endpoint");
            Throws<OverflowException>(() => Sum(workers, long.MaxValue, 1, -1));
            Throws<OverflowException>(() => Sum(workers, long.MinValue, -1, 1));
        }
    }

    private static void OrderedErrors()
    {
        // A single execution lane still has two blocks in its admission wave.
        // The earlier data error must survive a later CLR exception or read error.
        using var limit = CpuExecution.Limit(1);
        var first = new InvalidDataException("first block");
        foreach (var later in new Exception[] { new IOException(), new FormatException(), new ArithmeticException() })
        {
            using var stream = new Fragments("a\nb\n"u8.ToArray(), 1);
            var actual = Throws<InvalidDataException>(() => LineReduction.Run(stream, 1,
                (b, _) => throw (b[0] == 'a' ? first : later), 2, 2));
            Check(ReferenceEquals(actual, first) && !stream.Closed, "Later block masked earlier failure");
        }
        foreach (bool earlier in new[] { true, false })
        {
            var read = new IOException("input");
            using var source = new Fragments("a\nb\n"u8.ToArray(), 1, (offset, _) =>
            {
                if (offset == 3) throw read;
            });
            var actual = Throws<Exception>(() => LineReduction.Run(source, 1,
                (_, _) => earlier ? throw first : [1], 2, 2));
            Check(ReferenceEquals(actual, earlier ? first : read) && !source.Closed, "Wrong read-ahead failure");
        }
        using var oversized = new Fragments("a\nbbb"u8.ToArray(), 1);
        var error = Throws<InvalidDataException>(() => LineReduction.Run(oversized, 1, (_, _) => throw first, 2, 2));
        Check(ReferenceEquals(error, first), "Oversize lookahead masked the earlier failure");
    }

    private static void CancelFromRead()
    {
        foreach (bool eof in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            using var source = new Fragments("ab"u8.ToArray(), 1, (_, count) =>
            {
                if ((count == 0) == eof) stop.Cancel();
            });
            int calls = 0;
            var error = Throws<OperationCanceledException>(() =>
                LineReduction.Run(source, 1, (_, _) => [++calls], 2, 2, stop.Token));
            Check(error.CancellationToken == stop.Token && calls == 0 && !source.Closed,
                "A read canceled but reduction still started");
        }
    }

    private enum Exit { Success, Fault, Cancel, IgnoreStop }

    private static async Task Gate(Exit exit)
    {
        using var budget = CpuExecution.Limit(2);
        using var stop = new CancellationTokenSource();
        using var input = new Fragments("a\nb\nc\nd\n"u8.ToArray(), 1);
        using var both = new CountdownEvent(2);
        using var release = new ManualResetEventSlim();
        var secondLeft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watchdog = TimeSpan.FromSeconds(15);
        var first = new InvalidDataException("earlier");
        int calls = 0, drained = 0, atExit = -1;
        long[] Reduce(byte[] block, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            Check(token == stop.Token && block is [_, 10], "Incorrect callback arguments");
            byte key = block[0];
            if (key > 'b')
            {
                Check(exit == Exit.Success && Volatile.Read(ref drained) == 2, "Premature next wave");
                return [key];
            }
            try
            {
                both.Signal();
                Check(both.Wait(watchdog), "Two independent blocks never overlapped");
                if (key == 'a')
                {
                    Check(release.Wait(watchdog), "Earlier callback was never released");
                    Check(block[0] == key, "Live block storage was overwritten");
                    if (exit == Exit.Fault) throw first;
                }
                else
                {
                    if (exit == Exit.Fault) throw new FormatException("later");
                    if (exit is Exit.Cancel or Exit.IgnoreStop) stop.Cancel();
                }
                if (exit == Exit.Cancel) token.ThrowIfCancellationRequested();
                return [key];
            }
            finally
            {
                Interlocked.Increment(ref drained);
                if (key == 'b') secondLeft.TrySetResult();
            }
        }

        var run = Task.Run(() =>
        {
            try { return LineReduction.Run(input, 1, Reduce, 2, 2, stop.Token); }
            finally { atExit = Volatile.Read(ref drained); }
        });
        try
        {
            await Task.WhenAny(secondLeft.Task, run).WaitAsync(watchdog);
            if (run.IsCompleted) await run;
            Check(secondLeft.Task.IsCompleted && !run.IsCompleted && calls == 2 && drained == 1,
                "Reduction escaped or started more blocks before drain");
        }
        finally { release.Set(); }
        try
        {
            var sum = await run.WaitAsync(watchdog);
            Check(exit == Exit.Success && sum is [394] && calls == 4, "Incorrect success or swallowed stop");
        }
        catch (OperationCanceledException e) when (exit is Exit.Cancel or Exit.IgnoreStop &&
            e.CancellationToken == stop.Token) { }
        catch (InvalidDataException e) when (exit == Exit.Fault && ReferenceEquals(e, first)) { }
        Check(atExit == 2 && !input.Closed && (exit == Exit.Success || calls == 2),
            "Missing drain or work admitted after failure");
    }

    public static async Task Main()
    {
        Validate();
        bool large = Environment.GetEnvironmentVariable("MONADSHARP_STRESS") == "1";
        if (large) LargeInput();
        int framingCases = Framing();
        Arithmetic();
        OrderedErrors();
        CancelFromRead();
        foreach (var exit in Enum.GetValues<Exit>()) await Gate(exit);
        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, framingCases, large, gates = Enum.GetNames<Exit>() }));
    }
}
