// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    internal async Task<object> ExecuteAsync(object[] args, CancellationToken token, IterationOptions? iterations,
        Func<HostBinding, object[], CancellationToken, Task<object>> provider, int maxPending,
        AsyncEntryLog? log, bool reference, ReadyLoops? loops = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        loops?.Begin();
        log?.Start();
        using var stop = new CancellationTokenSource();
        var session = new AsyncSession(this, token, iterations, provider, maxPending, stop, log);
        var registration = token.UnsafeRegister(static o => ((AsyncSession)o!).RequestStop(), session);
        string terminal = "failed";
        try
        {
            token.ThrowIfCancellationRequested();
            if (args.Length != entry.Inputs.Length)
                throw new InvalidDataException($"Expected {entry.Inputs.Length} arguments for {entry.Name}.");
            var inputs = new object[args.Length];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = Snapshot(entry.Inputs[i], args[i]);
            if (loops != null && iterations == null && callLimit == null && library == null)
            {
                var schedule = new ReadyPlan(this, loops, inputs, reference);
                if (loops.Candidates != 0) session.Schedule = schedule;
            }
            var calls = callLimit is int limit ? new Calls(limit) : null;
            object value = reference
                ? await new CheckedEvaluation(this, session, calls).Run(inputs).ConfigureAwait(false)
                : await new PreparedEvaluation(this, session, calls).Run(inputs).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            terminal = "completed";
            return value;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (token.IsCancellationRequested)
            {
                terminal = "canceled";
                session.RequestStop();
                token.ThrowIfCancellationRequested();
            }
            throw;
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
            // Cancellation can synchronously settle the last provider and
            // reenter this finally before the remaining callbacks have run.
            await session.StopCompletion.ConfigureAwait(false);
            log?.Finish(terminal);
        }
    }

    // Only this adapter crosses the host boundary. A queued provider has
    // not yet started. Keep the claim through provider cleanup and validation.
    private sealed class AsyncSession(EntryRunner runner, CancellationToken token, IterationOptions? iterations,
        Func<HostBinding, object[], CancellationToken, Task<object>> provider, int maxPending,
        CancellationTokenSource stop, AsyncEntryLog? log) : IterationSession(token, iterations)
    {
        private int occurrence;
        private int requested;
        private TaskCompletionSource? stopping;
        public int MaxPending => maxPending;
        public Task StopCompletion => Volatile.Read(ref stopping)?.Task ?? Task.CompletedTask;

        public void RequestStop()
        {
            if (Interlocked.Exchange(ref requested, 1) == 0) log?.Record("cancel-requested");
            Stop();
        }

        public void Stop()
        {
            if (Volatile.Read(ref stopping) != null) return;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref stopping, done, null) != null) return;
            try { stop.Cancel(); }
            catch (AggregateException error) when (!error.Flatten().InnerExceptions.Any(e => e is OutOfMemoryException))
            {
                // A provider's cancellation observer cannot replace a caller
                // cancellation or a request-wide quota refusal.
                log?.Record("cancel-callback-failed");
            }
            finally { done.SetResult(); }
        }

        public ReadyPlan? Schedule;
        public async Task<object> Invoke(Activity a, HostBinding binding, object[] inputs)
        {
            var id = ++occurrence;
            void Record(string phase) => log?.Record(phase, id, a.Name, a.Id);
            Check();
            Record("admitted");
            bool withdrawn = false;
            try
            {
                var result = await runner.effects.InvokeAsync(binding, stop.Token, async active =>
                {
                    active.ThrowIfCancellationRequested();
                    // A caller callback can release this claim's predecessor
                    // before cancellation reaches the provider token.
                    if (Token.IsCancellationRequested)
                    {
                        withdrawn = true;
                        Token.ThrowIfCancellationRequested();
                    }
                    Record("started");
                    var task = provider(binding, inputs, active) ??
                        throw new InvalidDataException("Provider returned no task.");
                    if (!task.IsCompleted) Record("pending");
                    var value = await task.ConfigureAwait(false);
                    return Snapshot(a.Type, value);
                }).ConfigureAwait(false);
                Record("settled");
                return result;
            }
            catch (OperationCanceledException) when (withdrawn)
            {
                // Signal other providers only after releasing the receiver.
                RequestStop();
                Record("canceled");
                throw;
            }
            catch (OperationCanceledException error)
            {
                if (!stop.IsCancellationRequested || error.CancellationToken != stop.Token)
                {
                    Record("failed");
                    throw new InvalidDataException("Provider cancellation did not match the invocation.", error);
                }
                Record("canceled");
                throw;
            }
            catch
            {
                Record("failed");
                throw;
            }
        }
    }

    // The checked iterator and the prepared instruction machine each describe
    // their next demands. Only this driver mutates the request's ready stack.
    // A provider continuation can finish in any order but never runs a slot.
    private abstract class Evaluation<T>(AsyncSession request) where T : notnull
    {
        protected readonly AsyncSession Session = request;
        // Whether to settle a whole product belongs to the consuming edge.
        // A single producer can feed both a projection and an eager handoff.
        private readonly record struct Edge(Job? Parent, bool Whole);
        private sealed class Job(T key, Edge edge)
        {
            public readonly T Key = key;
            public readonly Edge First = edge;
            public List<Edge>? Others;
            public int Waiting;
        }

        private readonly Dictionary<T, Job> active = [];
        private readonly Stack<(T Key, Edge Edge, bool Resume)> ready = [];
        private readonly List<(Job Owner, Task<object> Reply)> pending = [];
        private Job? current;

        protected abstract bool Settled(T key);
        protected abstract bool Completion(T key, out T completion);
        protected abstract object? Step(T key);
        protected abstract void Finish(T key, object? reply, Exception? error);
        protected abstract void Abandon(T key);

        // Post siblings in reverse demand order. A shared slot has one active
        // producer and one edge per waiting use. Never recurse through callers.
        protected void Need(T key, bool whole = false)
        {
            if (current != null) current.Waiting++;
            ready.Push((key, new(current, whole), false));
        }

        private void Release(T key, Edge edge)
        {
            // Transfer the existing wait to the memoized completion, without
            // imposing a barrier on another result, field or completion root.
            if (edge.Whole && Completion(key, out var completion))
                ready.Push((completion, new(edge.Parent, false), false));
            else if (edge.Parent is { } parent && --parent.Waiting == 0)
                ready.Push((parent.Key, new(parent, false), true));
        }

        private void Complete(Job job, object? reply = null, Exception? error = null)
        {
            Finish(job.Key, reply, error);
            active.Remove(job.Key);
            Release(job.Key, job.First);
            if (job.Others != null)
                foreach (var edge in job.Others) Release(job.Key, edge);
        }

        // Request stops escape value recovery. Ordinary failures remain on
        // their producer so the original join determines which error wins.
        private static bool Capturable(Exception error) =>
            error is not (OutOfMemoryException or IterationLimitException or EntryCallLimitException or CheckedWorkLimitException);

        // The driver never mutates pending during a synchronous loop batch.
        private bool Incomplete() => pending.Exists(static p => !p.Reply.IsCompleted);

        private void Resolve(Job job, LoopCall call)
        {
            var answer = Session.Schedule!.Take(call, Incomplete, Session.Token);
            Complete(job, answer.Value, answer.Error);
        }

        protected async Task Drain()
        {
            try
            {
                // Keep the original stack, cap and admission order. While
                // stalled, execute the proved pure frontier, never a host.
                List<(Job Owner, LoopCall Call)>? parked = null;
                while (ready.Count != 0 || pending.Count != 0 || parked?.Count > 0)
                {
                    Session.Check();
                    if (ready.Count == 0 || pending.Count == Session.MaxPending)
                    {
                        Session.Schedule?.Fill(Incomplete, Session.Token);
                        if (parked?.Count > 0)
                        {
                            foreach (var pair in parked) Resolve(pair.Owner, pair.Call);
                            parked.Clear();
                            continue;
                        }
                        int i = pending.FindIndex(static p => p.Reply.IsCompleted);
                        if (i < 0)
                        {
                            await Task.WhenAny(pending.Select(static p => p.Reply)).ConfigureAwait(false);
                            i = pending.FindIndex(static p => p.Reply.IsCompleted);
                        }
                        var (owner, reply) = pending[i];
                        pending.RemoveAt(i);
                        object value;
                        try { value = await reply.ConfigureAwait(false); }
                        catch (Exception error) when (Capturable(error))
                        {
                            Complete(owner, error: error);
                            continue;
                        }
                        Complete(owner, value);
                        continue;
                    }

                    var (key, edge, resume) = ready.Pop();
                    Job job;
                    if (resume) job = edge.Parent!;
                    else if (Settled(key)) { Release(key, edge); continue; }
                    else if (active.TryGetValue(key, out var earlier))
                    {
                        if (edge.Parent != null || edge.Whole) (earlier.Others ??= []).Add(edge);
                        continue;
                    }
                    else active.Add(key, job = new(key, edge));

                    current = job;
                    object? provider;
                    try { provider = Step(key); }
                    catch (Exception error) when (Capturable(error) && !Session.Token.IsCancellationRequested)
                    {
                        Complete(job, error: error);
                        continue;
                    }
                    finally { current = null; }
                    if (provider is Task<object> task) pending.Add((job, task));
                    else if (provider is LoopCall loop)
                    {
                        if (Session.Schedule!.CanPark(loop)) (parked ??= []).Add((job, loop));
                        else Resolve(job, loop);
                    }
                    else if (job.Waiting == 0) Complete(job);
                }
                if (active.Count != 0) throw new InvalidDataException("Unsettled demand in linked entry.");
                Session.Check();
            }
            finally
            {
                // A request-wide stop also interrupts queued claims. A provider
                // ignoring cancellation must still settle before we return.
                if (pending.Count != 0)
                {
                    try { Session.Stop(); }
                    finally
                    {
                        foreach (var (_, reply) in pending)
                            try { await reply.ConfigureAwait(false); }
                            catch (Exception error) when (error is not OutOfMemoryException) { }
                    }
                }
                if (active.Count != 0) AbandonActive();
            }
        }

        private void AbandonActive()
        {
            // Only the first demand owns the work. Later uses wait for it.
            // Count the job itself and each still-active child. Queued
            // demands never started and have no resources to release.
            foreach (var job in active.Values) job.Waiting = 1;
            foreach (var job in active.Values)
                if (job.First.Parent is { } owner) owner.Waiting++;

            // Release from the inside out, including long chains of
            // suspended projections, without recursion or a second stack.
            foreach (var job in active.Values)
                for (Job? work = job; work != null && --work.Waiting == 0; work = work.First.Parent)
                    Abandon(work.Key);
        }
    }
}
