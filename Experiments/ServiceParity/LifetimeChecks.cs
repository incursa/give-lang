// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Monad.Runtime;
using Quoting;

namespace ServiceParity;

internal static class LifetimeChecks
{
    private sealed class Observer : SynchronizationContext { }

    private sealed class Receiver(Thread origin, ManualResetEventSlim released)
    {
        public Task<int> Lookup(int request, CancellationToken token)
        {
            // A queued continuation must not finish until the original
            // synchronous SetResult call has completely unwound.
            if (Thread.CurrentThread != origin) released.Wait();
            return Task.FromResult(4);
        }

        public Task<int> Publish(int amount, CancellationToken token) => Task.FromResult(amount);
    }

    // Keep the receiver, delegates and temporary inputs off the collector's stack.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> Job, WeakReference Target) Invoke(bool tracing, bool install)
    {
        using var trace = tracing ? CallbackTrace.Begin() : null;
        using var released = new ManualResetEventSlim();
        var gate = new TaskCompletionSource<int>();
        var receiver = new Receiver(Thread.CurrentThread, released);
        int armed = 0;
        var owner = new AsyncLocal<int?>(e =>
        {
            if (e.ThreadContextChanged && e.CurrentValue == 1 && Interlocked.Exchange(ref armed, 0) == 1 && install)
                SynchronizationContext.SetSynchronizationContext(new Observer());
        });
        owner.Value = 1;
        var job = Service.Quote(37, (_, _) => gate.Task, receiver.Lookup, receiver.Publish, default);
        owner.Value = 2;
        Volatile.Write(ref armed, 1);
        try { gate.SetResult(1); }
        finally { released.Set(); }
        int result = job.GetAwaiter().GetResult();
        if (result != 3037 || Volatile.Read(ref armed) != 0 || owner.Value != 2)
            throw new InvalidDataException("Missing foreign restoration or incorrect Quote result.");
        owner.Value = null;
        return (job, new WeakReference(receiver));
    }

    private static int Live(WeakReference[] targets)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return targets.Count(t => t.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Retain(bool tracing, bool install, out WeakReference[] targets)
    {
        var samples = Enumerable.Range(0, 8).Select(_ => Invoke(tracing, install)).ToArray();
        targets = [.. samples.Select(s => s.Target)];
        int live = Live(targets);
        GC.KeepAlive(samples);
        return live;
    }

    internal static int Run()
    {
        int status = 0;
        foreach (bool tracing in new[] { false, true })
        foreach (bool install in new[] { false, true })
        {
            int held = Retain(tracing, install, out var targets);
            int dropped = Live(targets);
            Console.WriteLine($"tracing={tracing} install={install} held={held} dropped={dropped}");
            // Completion can wake the observer before a worker returns from
            // its final callback. Report the counts and flag cohort retention.
            if (held == targets.Length && dropped == 0) status = 2;
            else if (held != 0 || dropped != 0) status = Math.Max(status, 1);
        }
        return status;
    }
}
