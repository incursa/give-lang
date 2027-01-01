// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("Assembly.Job")] private sealed record Job(int Part, int[] Prerequisites);
    [GiveRecord("Assembly.Batch")] private sealed record Batch(Job[] Jobs);
    [GiveRecord("Assembly.Dispatch")] private sealed record Dispatch(int[] Parts, int[] Slots, int[] Waiting, int Last);

    private static void Dependencies()
    {
        var source = Source("Dependencies");
        var library = GiveModule.Create("Give.Dependencies", [source]);
        var model = Compile(Source("DependencyCases"), [source], [library]);
        var expect = Expectations(model, "DependencyCases", cil: true);
        int[] sequence = [1, 2, 3, 0];
        for (int i = 0; i < sequence.Length; i++)
        {
            expect("Inspect", sequence[i], [0, i]);
            expect("Inspect", i, [1, sequence[i]]);
            expect("Inspect", 10 + sequence[i], [2, i]);
            expect("Inspect", 10 + i, [3, i]);
            expect("Inspect", i == 1 ? 0 : 1, [11, i]);
        }
        const ScalarFailure bounds = ScalarFailure.Bounds;
        const ScalarFailure contract = ScalarFailure.Contract;
        foreach (int bad in new[] { int.MinValue, -1, 4, int.MaxValue })
        {
            foreach (int mode in new[] { 0, 1, 2, 3, 11 }) expect("Inspect", bounds, [mode, bad]);
            foreach (int mode in new[] { 4, 5 }) expect("Inspect", contract, [mode, bad]);
        }
        expect("Inspect", -1, [6, 0]);
        expect("Inspect", 0, [7, 0]);
        expect("Inspect", bounds, [8, 0]);
        expect("Inspect", 3, [9, 0]);
        expect("Inspect", 3, [10, 0]);
        foreach (int mode in new[] { 12, 13, 14 }) expect("Inspect", contract, [mode, 1]);
        expect("Inspect", 4, [15, 0]);
        expect("Inspect", 45, [16, 0]);
        foreach (int n in new[] { 1, 2, 8, 31, 128 })
        foreach (int position in new[] { 0, n / 2, n - 1 }.Distinct())
            expect("Chain", n - 1 - position, [n, position]);

        CheckChainBudget(model);
        CheckAssembly(source, library);
        RejectDependencyUses(source, library);
    }

    private static void CheckChainBudget(EntryPackage model)
    {
        const string entry = "DependencyCases.Chain";
        var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        var emitted = CompiledColumns.Compile(new EntryPackage(model.Definitions, [entry]));
        // A reversed chain forces a repeated-scan scheduler through n passes.
        // Count logical loop visits, independent of elapsed time or allocation.
        foreach (int n in new[] { 16, 128 })
        {
            long visits = 0;
            Check(runner.RunChecked([n, 0], default, new(observe: e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
            })).Equals(n - 1) && visits > 0 && visits <= 8 * n, $"Chain of {n} took {visits} visits");
            foreach (var run in new Func<IterationOptions, object>[]
            {
                limit => runner.RunChecked([n, 0], default, limit),
                limit => runner.Run([n, 0], default, limit),
                limit => emitted.Run([n, 0], iterations: limit)
            })
            {
                Check(run(new(visits)).Equals(n - 1), "Exact chain visit limit");
                Reject<IterationLimitException>(() => run(new(visits - 1)));
            }
        }
    }

    private static void CheckAssembly(SourceText source, GiveModule library)
    {
        var client = Source("Assembly");
        var application = GiveModule.CreateWithImports("Assembly", [client], [library], new());
        var changed = GiveModule.Create("Give.Dependencies", [new(source.Text + "\n", source.Path)]);
        Reject<InvalidDataException>(() => GiveModule.ReadMany([Pin(application), Pin(changed)], new()), "Stale pin");
        var pins = GiveModule.ReadMany([Pin(library)], new());
        var direct = GivePackage.BindComponent<Batch, Dispatch>("Assembly.Plan", [client, source]);
        var pinned = GivePackage.BindComponent<Batch, Dispatch>("Assembly.Plan", [client], pins);
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(Job[] jobs)
            {
                var batch = new Batch(jobs);
                var expected = Scan(jobs);
                var actual = strict ? component.RunChecked(batch) : component.Run(batch);
                Check(actual.Parts.SequenceEqual(expected.Parts) && actual.Slots.SequenceEqual(expected.Slots)
                    && actual.Waiting.SequenceEqual(expected.Waiting) && actual.Last == expected.Last,
                    $"Unexpected dispatch for {string.Join(" / ", jobs.Select(j => string.Join(",", j.Prerequisites)))}");
            }
            Compare([]);
            Compare([new(7, [1, 2, 1]), new(2, [3]), new(2, [3]), new(4, [])]);
            // Every directed graph on three jobs, including all self and mutual links.
            for (int mask = 0; mask < 512; mask++)
                Compare(Enumerable.Range(0, 3).Select(i => new Job(100 - i,
                    Enumerable.Range(0, 3).Where(j => (mask & (1 << (i * 3 + j))) != 0).ToArray())).ToArray());

            var random = new Random(1903);
            foreach (int size in new[] { 4, 13, 38 })
            for (int sample = 0; sample < 6; sample++)
            {
                // Shuffle an acyclic graph to exercise both directions of release.
                int[] ids = Enumerable.Range(0, size).ToArray();
                random.Shuffle(ids);
                Job[] jobs = new Job[size];
                for (int i = 0; i < size; i++)
                    jobs[ids[i]] = new Job(ids[i], ids.Take(i).Where(_ => random.Next(4) == 0).ToArray());
                Compare(jobs);
                Compare(jobs.Select(j => new Job(j.Part, j.Prerequisites.Reverse().ToArray())).ToArray());
            }
            foreach (int bad in new[] { int.MinValue, -1, 2, int.MaxValue })
            {
                var result = component.TryRun(new([new(0, [0]), new(1, [0, bad])]), strict);
                Check(result is ScalarResult<Dispatch>.Failure { Kind: ScalarFailure.Contract },
                    "Invalid link hidden behind cycle");
            }
        }
    }

    // The reference repeatedly scans the input, allowing jobs later in the same
    // scan to use earlier results immediately. It uses no reverse links or buckets.
    private static Dispatch Scan(Job[] jobs)
    {
        var parts = new List<int>();
        int[] slots = Enumerable.Repeat(-1, jobs.Length).ToArray();
        int before;
        do
        {
            before = parts.Count;
            for (int i = 0; i < jobs.Length; i++)
                if (slots[i] < 0 && jobs[i].Prerequisites.All(id => slots[id] >= 0))
                {
                    slots[i] = parts.Count;
                    parts.Add(jobs[i].Part);
                }
        } while (parts.Count > before);
        var waiting = Enumerable.Range(0, jobs.Length).Where(i => slots[i] < 0).ToArray();
        return waiting.Length == 0 ? new([.. parts], slots, [], -1) : new([], [], waiting, waiting[^1]);
    }

    private static void RejectDependencyUses(SourceText source, GiveModule library)
    {
        var pins = GiveModule.ReadMany([Pin(library)], new());
        (string code, string use)[] invalid =
        [
            ("MS3058", "return TaskCount(AddTask<A>(NewDependencies<A>(), B(1)));"),
            ("MS5108", "return TaskCount(Needs<int>(NewDependencies<int>(), 0, \"0\"));"),
            ("GV2090", "return Count(NewDependencies<int>().heads);"),
            ("GV2090", "return Count(OrderTasks(NewDependencies<int>()).sequence);"),
            ("GV2090", "return BlockedCount(DependencyOrder<int>(int[](),int[](),int[](),0,-1));")
        ];
        foreach (var (code, use) in invalid)
        {
            var app = new SourceText($$"""
                namespace Refusal;
                import Give.Dependencies;
                private record A { int id; }
                private record B { int id; }
                public int main() { {{use}} }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([app, source]), code);
            Reject<InvalidDataException>(() => new GivePackage([app], modules: pins), code);
        }
    }
}
