// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static partial class Program
{
    private static int normal, stopped, controls;
    private static string context = "";

    private static void Check(bool test, string message)
    {
        if (!test) throw new InvalidDataException($"{context} {message}");
    }

    private static async Task Main(string[] args)
    {
        if (args is ["--shipping", _] or ["--shipping", _, "--negative"])
        {
            await CarrierChecks.Run(args[1], args.Length == 3);
            return;
        }
        if (args is ["--quote", var plans])
        {
            await QuoteChecks.Run(plans);
            return;
        }
        if (args.Length != 0) throw new ArgumentException("Expected --shipping PACKAGE [--negative], --quote DIR or no arguments.");
        await ReuseSchedules.Run();
        Console.WriteLine("PASS 16 shared runner schedules, cancellation, cleanup, late faults and reuse");
        await NestedSchedules.Run();
        Console.WriteLine("PASS nested results, shared projections, prerequisite and audit schedules, cleanup and contention");
        int cases = 0;
        foreach (var example in Case.All())
        {
            cases++;
            await Exercise(example).WaitAsync(TimeSpan.FromSeconds(30));
        }
        await Stops().WaitAsync(TimeSpan.FromSeconds(15));
        int pairs = await Receivers().WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine($"PASS {cases} models, {controls} synchronous controls, {normal} async schedules, " +
            $"{stopped} cancellation schedules, {pairs} contending pairs");
    }

    private static IEnumerable<int> Masks(string sites)
    {
        int all = sites.Aggregate(0, (mask, site) => mask | Case.Bit(site));
        for (int mask = 0; mask <= all; mask++)
            if ((mask & all) == mask) yield return mask;
    }

    // Within each group explore every ready subset, then every release order of
    // the held complement. Later groups are absent after a failed prerequisite.
    private static IEnumerable<string[]> Releases(string[] groups)
    {
        if (groups.Length == 0) { yield return []; yield break; }
        foreach (int mask in Masks(groups[0]))
        {
            string held = new(groups[0].Where(site => (mask & Case.Bit(site)) != 0).ToArray());
            foreach (string order in Case.Permute(held))
                foreach (var tail in Releases(groups[1..])) yield return [order, .. tail];
        }
    }

    private static async Task Exercise(Case example)
    {
        var errors = Case.Sites.ToDictionary(c => c, c => new IOException($"failure at {c}"));
        // Reuse runners across edits to readiness, failure and cancellation.
        Trial current = null!;
        var sync = new EntryRunner(example.Entry, (b, args) => current.Immediate(b, args));
        var asyncRunner = new AsyncEntryRunner(example.Entry, (b, args, token) => current.Start(b, args, token));
        foreach (bool reference in new[] { true, false })
        {
            foreach (int faults in Masks(string.Concat(example.Groups)))
            {
                var (groups, failure) = example.Expected(faults);
                string expected = string.Concat(groups);
                string label = $"{example.Name}, checked={reference}, faults={faults}";
                context = label;
                current = new(example, errors, faults, "", default);
                object? answer = null;
                Exception? thrown = null;
                try { answer = reference ? sync.RunChecked([example.Seed]) : sync.Run([example.Seed]); }
                catch (Exception e) { thrown = e; }
                current.Verify(expected, answer, thrown, failure, false);
                controls++;

                foreach (string[] release in Releases(groups))
                {
                    int count = release.Sum(o => o.Length);
                    // -1 lets every callback settle. Nonnegative cuts stop the
                    // request immediately before releasing that held callback.
                    for (int cut = -1; cut < count; cut++)
                    {
                        context = $"{label}, held={string.Join('/', release)}, cancel={cut}";
                        current = new(example, errors, faults, string.Concat(release), default);
                        await current.Play(asyncRunner, reference, groups, release, failure, cut);
                        if (cut < 0) normal++; else stopped++;
                    }
                }

                foreach (char site in expected.Prepend('!'))
                {
                    context = $"{label}, cancel on admission {site}";
                    current = new(example, errors, faults, "", site);
                    await current.Play(asyncRunner, reference, groups, [], failure, -1);
                    stopped++;
                }
            }
        }
    }

    private sealed class Trial(Case example, Dictionary<char, IOException> errors, int faults,
        string held, char cancelAt)
    {
        private readonly Dictionary<char, TaskCompletionSource<object>> releases =
            held.ToDictionary(c => c, _ => new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously));
        private readonly Dictionary<char, TaskCompletionSource> entered =
            Case.Sites.ToDictionary(c => c, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        private readonly System.Collections.Concurrent.ConcurrentQueue<char> admissions = new();
        private CancellationTokenSource? cancellation;

        private bool Failed(char site) => (faults & Case.Bit(site)) != 0;
        private string Seen => new(admissions.ToArray());

        private char Enter(HostBinding binding, object[] args)
        {
            char site = binding.Contract.Name[^1];
            Check(site == 'W' ? args.Length == 0 : args is [int n] && n == example.Seed, "wrong input");
            admissions.Enqueue(site);
            Check(entered[site].TrySetResult(), "provider started more than once");
            return site;
        }

        internal object Immediate(HostBinding binding, object[] args)
        {
            char site = Enter(binding, args);
            return Failed(site) ? throw errors[site] : example.Response(site);
        }

        internal Task<object> Start(HostBinding binding, object[] args, CancellationToken token)
        {
            Check(token.CanBeCanceled && !token.IsCancellationRequested, "late start");
            char site = Enter(binding, args);
            if (site == cancelAt) cancellation!.Cancel();
            if (releases.TryGetValue(site, out var signal)) return signal.Task;
            return Failed(site) ? Task.FromException<object>(errors[site]) : Task.FromResult<object>(example.Response(site));
        }

        internal void Verify(string expected, object? value, Exception? error, char failure, bool canceled)
        {
            Check(Seen == expected, $"expected {expected}, observed {Seen} with {error}");
            if (canceled)
                Check(error is OperationCanceledException stop && stop.CancellationToken == cancellation!.Token,
                    $"incorrect cancellation {error}");
            else if (failure != default)
                Check(ReferenceEquals(error, errors[failure]), $"expected fault {failure}, observed {error}");
            else Check(error == null && value is int n && n == example.Value, $"unexpected value {value} or {error}");
        }

        internal async Task Play(AsyncEntryRunner runner, bool reference, string[] groups,
            string[] release, char failure, int cut)
        {
            using var source = cancellation = new();
            var log = new AsyncEntryLog();
            if (cancelAt == '!') source.Cancel();
            Task<object> work = reference ? runner.RunCheckedAsync([example.Seed], source.Token, log: log) :
                runner.RunAsync([example.Seed], source.Token, log: log);
            string expected = "";
            if (cancelAt != default)
            {
                string all = string.Concat(groups);
                expected = all[..(all.IndexOf(cancelAt) + 1)];
            }
            else
            {
                int step = 0;
                for (int i = 0; i < groups.Length; i++)
                {
                    expected += groups[i];
                    if (release[i].Length == 0) continue;
                    var started = entered[groups[i][^1]].Task;
                    await Task.WhenAny(started, work);
                    Check(started.IsCompletedSuccessfully && Seen == expected, $"expected starts {expected}, got {Seen}");
                    foreach (char site in release[i])
                    {
                        if (step++ == cut) source.Cancel();
                        Check(!work.IsCompleted && Seen == expected, "published or crossed a held predecessor");
                        if (Failed(site)) releases[site].SetException(errors[site]);
                        else releases[site].SetResult(example.Response(site));
                    }
                    if (source.IsCancellationRequested) break;
                }
            }
            object? result = null;
            Exception? error = null;
            try { result = await work; }
            catch (Exception e) { error = e; }
            bool canceled = cut >= 0 || cancelAt != default;
            Verify(expected, result, error, failure, canceled);
            var saved = log.Read();
            string terminal = canceled ? "canceled" : failure != default ? "failed" : "completed";
            Check(saved.Finished && !saved.Truncated && saved.Events[^1].Phase == terminal, "missing terminal event");
            Check(saved.Events.Count(e => e.Phase == "started") == expected.Length &&
                saved.Events.Count(e => e.Occurrence != 0 && e.Phase is "settled" or "failed" or "canceled") == expected.Length,
                "lost admission or outcome");
            source.Cancel();
            Check(saved.Events.SequenceEqual(log.Read().Events), "late cancellation changed a finished log");
        }
    }
}
