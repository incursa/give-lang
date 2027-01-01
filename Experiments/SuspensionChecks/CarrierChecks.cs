// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;
using System.Globalization;
using System.Threading.Channels;
using System.Text.Json;

internal static class CarrierChecks
{
    sealed record Shot(int Zone, int Id, int Slot, TaskCompletionSource<object> Reply);
    sealed class CarrierFault(int zone) : Exception { public int Zone => zone; }

    internal static async Task Run(string package, bool negative)
    {
        const string operation = "host.Carrier.Rate";
        var read = new HostBinding(new(operation, ["int"], "int", Effect.Read));
        string[] replies = ["regular", "negative", "left", "right", "dual", "large", "large-left", "left-format", "right-format"];
        var deadline = TimeSpan.FromSeconds(4);
        static void Check(bool yes, string message)
        {
            if (!yes) throw new InvalidDataException(message);
        }
        static int Request(HostBinding binding, object[] args)
        {
            if (binding.Contract.Name != operation || args.Length != 1 || args[0] is not int code || code is not (17 or 18))
                throw new InvalidDataException("bad carrier linkage");
            return code;
        }
        static object Reply(string type, int zone)
        {
            bool left = zone == 17;
            if (type == "dual" || type == "left" && left || type == "right" && !left)
                throw new CarrierFault(zone);
            if (type == "left-format" && left || type == "right-format" && !left) return "unknown";
            if (type == "large" || type == "large-left" && left) return int.MaxValue;
            if (type == "negative" && left) return -1;
            return left ? 17 : 29;
        }
        static async Task<string> Outcome(Func<Task<object>> invoke, CancellationToken token = default)
        {
            object value;
            try { value = await invoke(); }
            catch (OperationCanceledException e) when (e.CancellationToken == token && token.IsCancellationRequested)
            { return "Canceled"; }
            catch (CarrierFault e) { return "Carrier" + e.Zone; }
            catch (Exception e) { return e.GetType().Name; }
            if (value is int n) return n.ToString(CultureInfo.InvariantCulture);
            if (value is not PublishedRecord { Type: "Options" } record || record.Fields.Count != 2)
                throw new InvalidDataException("untyped pair");
            string entry(string name)
            {
                var item = (PublishedRecord)record.Fields[name];
                Check(item.Type == "Estimate" && item.Fields.Count == 2, "projection type");
                return $"{(int)item.Fields["service"]}={(int)item.Fields["cents"]}";
            }
            return entry("parcel") + ";" + entry("express");
        }

        static async Task Release(Shot shot, string fixture, AsyncEntryLog log, TimeSpan guard)
        {
            // The channel can deliver a new shot before Hold returns its task to the runner.
            while (true)
            {
                var snapshot = log.Read();
                if (snapshot.Events.Any(e => e.Occurrence == shot.Id && e.Phase == "pending")) break;
                Check(!snapshot.Finished, "finish before pending");
                await log.WaitForChangeAsync(snapshot.Events.Count).WaitAsync(guard);
            }
            try { shot.Reply.SetResult(Reply(fixture, shot.Zone)); }
            catch (CarrierFault e) { shot.Reply.SetException(e); }
            while (true)
            {
                var snapshot = log.Read();
                if (snapshot.Events.Any(e => e.Occurrence == shot.Id && e.Phase is "settled" or "failed" or "canceled")) return;
                Check(!snapshot.Finished, "finish before settlement");
                await log.WaitForChangeAsync(snapshot.Events.Count).WaitAsync(guard);
            }
        }

        int scenarios = 0;
        foreach (string origin in new[] { "manual", "ordinary" })
        {
            byte[] wire = origin == "manual" ? CarrierPlans.Emit(negative) : File.ReadAllBytes(package);
            var pkg = EntryPackage.Read(wire);
            Check(pkg.Write().SequenceEqual(wire), "noncanonical program");
            var linked = pkg.Link(pkg.Exports, [read]);
            foreach (var root in CarrierPlans.Roots)
                foreach (bool strict in new[] { true, false })
                {
                    string fixture = "regular";
                    List<int> observed = [];
                    object Read(HostBinding binding, object[] args)
                    {
                        int code = Request(binding, args);
                        observed.Add(code);
                        return Reply(fixture, code);
                    }
                    var sync = new EntryRunner(linked[root], Read);
                    var ready = new AsyncEntryRunner(linked[root], (b, a, ct) => Task.FromResult(Read(b, a)));
                    foreach (string mode in new[] { "sync", "ready" })
                        foreach (string kind in replies)
                            foreach (int n in new[] { int.MinValue, -1, 0, 1, 2, int.MaxValue / 29, int.MaxValue })
                            {
                                observed.Clear();
                                fixture = kind;
                                var log = new AsyncEntryLog();
                                var outcome = await Outcome(() => mode == "sync"
                                    ? Task.FromResult(strict ? sync.RunChecked([n]) : sync.Run([n]))
                                    : strict ? ready.RunCheckedAsync([n], log: log) : ready.RunAsync([n], log: log));
                                if (mode == "ready")
                                {
                                    var state = log.Read();
                                    Check(state.Finished && !state.Truncated && state.Events.Count(e => e.Phase == "started") == observed.Count, "ready trace");
                                }
                                Console.WriteLine(JsonSerializer.Serialize(new { origin, root, strict, mode, kind, n, outcome, hits = observed }));
                                scenarios++;
                            }
                    foreach (string kind in replies.Append("stop-reply").Append("stop-dual").Append("pre"))
                        foreach (int capacity in new[] { 1, 2 })
                            foreach (bool reverse in new[] { false, true })
                            {
                                using var stop = new CancellationTokenSource();
                                var log = new AsyncEntryLog();
                                var waiting = Channel.CreateUnbounded<Shot>();
                                var released = new List<int>();
                                var admitted = new List<Shot>();
                                Task<object> Hold(HostBinding binding, object[] input, CancellationToken token)
                                {
                                    var evt = log.Read().Events.Last(e => e.Phase == "started");
                                    var shot = new Shot(Request(binding, input), evt.Occurrence, evt.Slot!.Value,
                                        new(TaskCreationOptions.RunContinuationsAsynchronously));
                                    Check(waiting.Writer.TryWrite(shot), "read not captured");
                                    return shot.Reply.Task;
                                }
                                if (kind == "pre") stop.Cancel();
                                var suspended = new AsyncEntryRunner(linked[root], Hold, maxPending: capacity);
                                object[] actual = [2];
                                var running = Outcome(() => strict ? suspended.RunCheckedAsync(actual, stop.Token, log: log) :
                                    suspended.RunAsync(actual, stop.Token, log: log), stop.Token);
                                actual[0] = int.MaxValue;
                                var initial = log.Read().Events.Count(e => e.Phase == "pending");
                                Check(initial <= capacity, "capacity exceeded");
                                if (kind.StartsWith("stop-", StringComparison.Ordinal) && initial > 0)
                                {
                                    stop.Cancel();
                                    Check(!running.IsCompleted && !log.Read().Finished, "cancel skipped drain");
                                }
                                while (!running.IsCompleted || waiting.Reader.Count != 0)
                                {
                                    if (waiting.Reader.Count == 0)
                                    {
                                        await Task.WhenAny(running, waiting.Reader.WaitToReadAsync().AsTask()).WaitAsync(deadline);
                                        if (running.IsCompleted && waiting.Reader.Count == 0) break;
                                    }
                                    List<Shot> batch = [];
                                    while (waiting.Reader.TryRead(out var shot)) { admitted.Add(shot); batch.Add(shot); }
                                    if (reverse) batch.Reverse();
                                    foreach (var shot in batch)
                                    {
                                        released.Add(shot.Zone);
                                        await Release(shot, kind == "stop-dual" ? "dual" : kind, log, deadline);
                                        Check(admitted.All(s => s.Reply.Task.IsCompleted) || !running.IsCompleted, "outstanding field lost");
                                    }
                                }
                                var result = await running.WaitAsync(deadline);
                                var trace = log.Read();
                                Check(trace.Finished && !trace.Truncated && trace.Events.Count(e => e.Phase == "started") == admitted.Count, "terminal count");
                                Check(admitted.Count <= 2 && admitted.Select(s => s.Id).Distinct().Count() == admitted.Count, "repeated occurrence");
                                Console.WriteLine(JsonSerializer.Serialize(new
                                {
                                    origin,
                                    root,
                                    strict,
                                    mode = "held",
                                    kind,
                                    capacity,
                                    reverse,
                                    n = 2,
                                    initial,
                                    outcome = result,
                                    hits = admitted.Select(s => s.Zone),
                                    slots = admitted.Select(s => s.Slot),
                                    released,
                                    phases = trace.Events.Select(e => e.Phase)
                                }));
                                scenarios++;
                            }
                }
        }
        Console.Error.WriteLine($"Captured {scenarios} scheduling observations");
    }
}
