// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using Monad.Runtime;
using Quoting;
using Provider = System.Func<int, System.Threading.CancellationToken, System.Threading.Tasks.Task<int>>;

namespace ServiceParity;

internal static class TransferChecks
{
    private enum Outcome { Success, Fault, CanceledFault, CancelBeforeReply }
    private sealed class Observer : SynchronizationContext { }
    private sealed record Scenario(bool Install, bool Suppress, bool ChangeLookup = false, bool DelayInstall = false);
    private sealed record Sample(Task<int> Work, WeakReference[] Targets);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private sealed class Request
    {
        private readonly int id;
        private readonly Scenario scenario;
        private readonly Outcome outcome;
        private readonly CancellationTokenSource source = new();
        private readonly AsyncLocal<int> marker;
        private readonly AsyncLocal<object?> payload = new();
        private readonly object owned = new();
        private readonly TaskCompletionSource<int>[] held;
        private readonly TaskCompletionSource[] suspended = [new(), new(), new()];
        private readonly Exception error;
        private readonly CallbackTrace? trace;
        private readonly Sample sample;
        private int armed, changes, calls;
        private readonly Thread?[] owners = new Thread?[3];

        internal Request(Outcome outcome, Scenario scenario, bool tracing, bool queued)
        {
            this.scenario = scenario;
            this.outcome = outcome;
            id = 13 + (int)outcome;
            error = outcome == Outcome.Fault ? new IOException("publish") : new OperationCanceledException(source.Token);
            var options = queued ? TaskCreationOptions.RunContinuationsAsynchronously : TaskCreationOptions.None;
            held = [new(options), new(options), new(options)];
            marker = new AsyncLocal<int>(Changed);
            payload.Value = owned;
            marker.Value = id;
            using var observer = tracing ? CallbackTrace.Begin() : null;
            trace = observer;
            Provider gate = Callback, lookup = Callback, publish = Callback;
            WeakReference[] targets = [new(this), new(owned), new(ExecutionContext.Capture()!),
                new(gate), new(lookup), new(publish)];
            sample = new(Service.Quote(id, gate, lookup, publish, source.Token), targets);
            suspended[0].SetResult();
        }

        // Enter with a foreign context on each release. Mutate the first
        // restoration once, leaving the next provider to check the second.
        // Signal the next hold as its invocation context unwinds. Never
        // throw assertions from a CLR context notification.
        private void Changed(AsyncLocalValueChangedArgs<int> change)
        {
            if (!change.ThreadContextChanged) return;
            if (change.CurrentValue == id && Interlocked.Exchange(ref armed, 0) == 1)
            {
                int stage = Interlocked.Increment(ref changes);
                payload.Value = new object();
                if (scenario.Install && (!scenario.DelayInstall || stage > 1))
                    SynchronizationContext.SetSynchronizationContext(new Observer());
                if (scenario.Suppress && !ExecutionContext.IsFlowSuppressed()) ExecutionContext.SuppressFlow();
            }
            int count = Volatile.Read(ref calls);
            if (change.PreviousValue == id && change.CurrentValue != id && count is 2 or 3 &&
                owners[count - 1] == Thread.CurrentThread)
                suspended[count - 1].TrySetResult();
        }

        private Task<int> Callback(int value, CancellationToken token)
        {
            int stage = Interlocked.Increment(ref calls) - 1;
            if (token != source.Token || marker.Value != id || payload.Value != owned ||
                value != (stage == 2 ? 3000 + id : id) || ExecutionContext.IsFlowSuppressed() ||
                SynchronizationContext.Current != null)
                throw new InvalidDataException($"Wrong input or context at request {id} stage {stage}.");
            owners[stage] = Thread.CurrentThread;
            if (scenario.ChangeLookup && stage == 1) payload.Value = null;
            return held[stage].Task;
        }

        internal void Release(int stage)
        {
            var work = sample.Work;
            Task.WhenAny(suspended[stage].Task, work).WaitAsync(Timeout).GetAwaiter().GetResult();
            if (work.IsCompleted)
                throw new InvalidDataException($"Early completion at request {id} stage {stage}.", work.Exception);
            if (Volatile.Read(ref calls) != stage + 1 || Volatile.Read(ref changes) != stage ||
                trace != null && trace.Snapshot().Length != 2 * stage + 1)
                throw new InvalidDataException($"Invalid hold at request {id} stage {stage}.");
            if (stage == 2 && outcome is Outcome.CanceledFault or Outcome.CancelBeforeReply)
            {
                source.Cancel();
                if (work.IsCompleted) throw new InvalidDataException("Abandoned pending publication.");
            }
            Volatile.Write(ref armed, 1);
            if (stage == 2 && outcome is Outcome.Fault or Outcome.CanceledFault) held[stage].SetException(error);
            else held[stage].SetResult(stage switch { 0 => -1, 1 => 4, _ => id * 37 });
            if (payload.Value != null || marker.Value != 0 || ExecutionContext.IsFlowSuppressed() ||
                SynchronizationContext.Current != null)
                throw new InvalidDataException("Provider context escaped into the releasing caller.");
        }

        internal Sample Finish()
        {
            var work = sample.Work;
            Task.WhenAny(work).WaitAsync(Timeout).GetAwaiter().GetResult();
            try
            {
                if (work.GetAwaiter().GetResult() != id * 37 || outcome != Outcome.Success)
                    throw new InvalidDataException("Unexpected receipt.");
            }
            catch (IOException e) when (outcome == Outcome.Fault && work.IsFaulted && ReferenceEquals(error, e)) { }
            catch (OperationCanceledException e) when (work.IsCanceled && e.CancellationToken == source.Token &&
                (outcome == Outcome.CancelBeforeReply || outcome == Outcome.CanceledFault && ReferenceEquals(error, e))) { }
            string final = outcome switch
            {
                Outcome.Fault => "failed",
                Outcome.CanceledFault => "canceled",
                _ => "ok"
            };
            if (changes != 3 || calls != 3 || trace != null && !trace.Snapshot().SequenceEqual([
                new CallbackEvent(1, "Quote", 2, "Authorize", "start"), new(2, "Quote", 2, "Authorize", "ok"),
                new(3, "Quote", 3, "Lookup", "start"), new(4, "Quote", 3, "Lookup", "ok"),
                new(5, "Quote", 7, "Publish", "start"), new(6, "Quote", 7, "Publish", final)]))
                throw new InvalidDataException("Lost activation or settlement.");
            source.Dispose();
            return sample;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Sample[] Batch(Scenario scenario, bool tracing, bool queued)
    {
        var requests = new Request[4];
        // Keep each request's notification handler out of the driver context.
        foreach (var outcome in Enum.GetValues<Outcome>())
            ExecutionContext.Run(ExecutionContext.Capture()!, _ =>
                requests[(int)outcome] = new(outcome, scenario, tracing, queued), null);
        for (int stage = 0; stage < 3; stage++)
            foreach (int index in stage == 1 ? new[] { 2, 0, 3, 1 } : new[] { 3, 1, 0, 2 })
                requests[index].Release(stage);
        return [.. requests.Select(r => r.Finish())];
    }

    internal static int Run()
    {
        Scenario[] cases = [new(true, false), new(false, true), new(true, true),
            new(true, false, DelayInstall: true), new(true, false, true), new(false, true, true)];
        int status = 0;
        foreach (bool tracing in new[] { false, true })
        foreach (var scenario in cases)
        foreach (bool queued in new[] { false, true })
        {
            var samples = Enumerable.Range(0, 4).SelectMany(_ => Batch(scenario, tracing, queued)).ToArray();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int[] live = [.. Enumerable.Range(0, samples[0].Targets.Length)
                .Select(i => samples.Count(s => s.Targets[i].IsAlive))];
            Console.WriteLine($"trace={tracing} queued={queued} {scenario} held={string.Join('/', live)}");
            GC.KeepAlive(samples);
            if (live.Any(n => n != 0)) status = 1;
        }
        return status;
    }
}
