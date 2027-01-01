// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    private static void Queues()
    {
        var source = Source("Queue");
        var library = GiveModule.Create("Give.Queues", [source]);
        var model = Compile(Source("QueueCases"), [source], [library]);
        var expect = Expectations(model, "QueueCases", cil: true);
        const ScalarFailure bounds = ScalarFailure.Bounds;
        foreach (var (left, right) in new[] { (0, 0), (1, 0), (0, 4), (3, 1), (2, 3), (9, 8) })
        {
            int[] original = [.. Enumerable.Range(10, left), .. Enumerable.Range(100, right)];
            foreach (int n in new[] { int.MinValue, -1, original.Length + 1, int.MaxValue })
                expect("Inspect", ScalarFailure.Contract, [left, right, n, 0, 0]);
            for (int drop = 0; drop <= original.Length; drop++)
            {
                int[] items = original[drop..];
                int[] later = [.. items, 500, 600, 601];
                void Inspect(int query, object result, int at = 0) =>
                    expect("Inspect", result, [left, right, drop, at, query]);
                Inspect(0, items.Length);
                Inspect(6, items.Length == 0 ? bounds : items[0]);
                Inspect(7, items.Length == 0 ? ScalarFailure.DivisionByZero : items[0]);
                Inspect(7, items.Length == 0 ? 33 : items[0], 3);
                Inspect(8, Math.Max(0, items.Length - 1));
                Inspect(9, items.Length > 1 ? items[1] : -1);
                Inspect(10, later.Length);
                for (int query = 1; query <= 5; query++)
                {
                    var expected = query switch { 4 => later, 5 => original, _ => items };
                    for (int i = 0; i < expected.Length; i++) Inspect(query, expected[i], i);
                    foreach (int i in new[] { int.MinValue, -1, expected.Length, int.MaxValue })
                        Inspect(query, bounds, i);
                }
            }
        }
        expect("Rotate", bounds, [0, 0]);
        CheckQueueVisits(model);
        RefuseQueueUses(source, library);
    }

    private static void CheckQueueVisits(EntryPackage model)
    {
        const string entry = "QueueCases.Rotate";
        var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        var emitted = CompiledColumns.Compile(new EntryPackage(model.Definitions, [entry]));
        foreach (var (width, steps) in new[] { (1, 0), (1, 61), (7, 102), (128, 384) })
        {
            int visits = width + steps;
            foreach (var run in new Func<IterationOptions, object>[]
            {
                limit => runner.RunChecked([width, steps], default, limit),
                limit => runner.Run([width, steps], default, limit),
                limit => emitted.Run([width, steps], iterations: limit)
            })
            {
                Check(run(new(visits)).Equals(2 * steps + width - 1), $"Rotate {width}/{steps} scanned the queue");
                Reject<IterationLimitException>(() => run(new(visits - 1)));
            }
        }
    }

    private static void RefuseQueueUses(SourceText source, GiveModule library)
    {
        var pins = GiveModule.ReadMany([Pin(library)], new());
        (string code, string use)[] invalid =
        [
            ("MS3058", "return QueueCount(Enqueue<A>(NewQueue<A>(), B(1)));"),
            ("MS3058", "return FrontOr<A>(NewQueue<A>(), B(1)).id;"),
            ("MS5108", "return QueueAt<int>(NewQueue<int>(), true);"),
            ("GV2090", "return NewQueue<int>().first;"),
            ("GV2090", "return Count(NewQueue<int>().pending);")
        ];
        foreach (var (code, use) in invalid)
        {
            var app = new SourceText($$"""
                namespace Refusal;
                import Give.Queues;
                private record A { int id; }
                private record B { int id; }
                public int main() { {{use}} }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([app, source]), code);
            Reject<InvalidDataException>(() => new GivePackage([app], modules: pins), code);
        }
    }
}
