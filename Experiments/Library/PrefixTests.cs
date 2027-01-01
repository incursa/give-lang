// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.Library;

internal static class PrefixTests
{
    private static Activity Arg(int id) =>
        new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Constant(int id, int n) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Sub(int id, int a, int b) =>
        new(id, Form.Apply, "Sub", "int", [a, b], [], []);
    private static Activity Select(int id, int flag, int a, int b) =>
        new(id, Form.Select, "Select", "int", [flag, a, b], [], []);

    private static void Expect<T>(Action test) where T : Exception
    {
        try { test(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Prefix search mismatch.");
    }

    private delegate PrefixReport Search(int alphabet, int depth, int split, int workers, CancellationToken token);

    private static Search Compile(PrefixSearchPlan plan)
    {
        var bytes = Cil.EmitSearch(plan);
        var restored = PrefixSearchPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        Check(bytes.SequenceEqual(Cil.EmitSearch(restored)));
        var assembly = Assembly.Load(bytes);
        Check(assembly.GetReferencedAssemblies().All(a =>
            a.Name is "System.Runtime" or "System.Private.CoreLib" or "Monad.Runtime"));
        return assembly.GetType("Monad.Generated.PrefixSearch")!.GetMethod("Run")!.CreateDelegate<Search>();
    }

    public static void Test()
    {
        // A second language-independent use: count strings with no repeated
        // symbols. The exact count is the falling factorial of alphabet size.
        var pair = Plan.Create([Arg(1), Arg(2), Arg(3), Sub(4, 1, 2),
            Constant(5, 0), Constant(6, 1), Select(7, 4, 5, 6)], 7);
        var decide = Plan.Create([Arg(1), Arg(2), Arg(3), Arg(4),
            Constant(5, 0), Constant(6, 1), Constant(7, 2), Constant(8, 3),
            Sub(9, 2, 4), Select(10, 9, 8, 7), Sub(11, 2, 3),
            Select(12, 11, 10, 6), Select(13, 1, 5, 12)], 13);
        var plan = new PrefixSearchPlan(pair, decide);
        var run = Compile(plan);
        int cases = 0;
        for (int alphabet = 1; alphabet <= 6; ++alphabet)
        for (int depth = 1; depth <= 7; ++depth)
        for (int split = 1; split <= 4; ++split)
        {
            var result = run(alphabet, depth, split, 2, default);
            int active = 1, candidates = 0, rejected = 0, frontier = 0;
            for (int i = 0; i < depth; ++i)
            {
                candidates += active * alphabet;
                rejected += active * i;
                active *= Math.Max(0, alphabet - i);
                if (i + 1 == split && split < depth) frontier = active;
            }
            Check(result.Solutions == active && result.Candidates == candidates &&
                result.Rejected == rejected && result.Frontier == frontier);
            var serial = run(alphabet, depth, split, 1, default);
            Check(serial == (result with { MapThreads = frontier == 0 ? 0 : 1 }));
            using (PrefixExecution.Redistribute())
            {
                var dynamicResult = run(alphabet, depth, split, 2, default);
                Check(dynamicResult with { MapThreads = serial.MapThreads } == serial);
            }
            cases++;
        }
        Check(run(256, 2, 1, 2, default) is { Solutions: 65280, Pairs: 65536, Rejected: 256 });
        Expect<ArgumentOutOfRangeException>(() => run(257, 1, 1, 2, default));
        Expect<ArgumentOutOfRangeException>(() => run(1, 33, 1, 2, default));
        Expect<OperationCanceledException>(() => run(1, 1, 1, 1, new(true)));
        Expect<InvalidDataException>(() => run(256, 4, 3, 2, default)); // frontier exhaustion
        foreach (int action in new[] { -1, 2, 3, 4 })
        {
            var bad = Compile(new(pair, Plan.Create([Arg(1), Arg(2), Arg(3), Arg(4), Constant(5, action)], 5)));
            Expect<InvalidDataException>(() => bad(3, 1, 1, 1, default));
        }
        Expect<InvalidDataException>(() => new PrefixSearchPlan(decide, pair));
        foreach (var a in new[] { Sub(4, 1, 2) with { Effect = Effect.Read },
            Sub(4, 1, 2) with { Name = "Div" }, Sub(4, 1, 2) with { After = [1] } })
            Expect<InvalidDataException>(() => new PrefixSearchPlan(Plan.Create([Arg(1), Arg(2), Arg(3), a], 1), decide));
        List<Activity> large = [Arg(1), Arg(2), Arg(3)];
        for (int i = 4; i <= 10; i++) large.Add(Sub(i, i - 1, i - 1));
        Expect<InvalidDataException>(() => Cil.EmitSearch(new(Plan.Create([.. large], 10), decide)));
        foreach (string mutation in new[] { plan.Write().Replace("v1", "v0"),
            plan.Write().Replace("\"Pair\"", "\"Decide\""), plan.Write().Replace("\"pure\"", "\"read\""),
            plan.Write().Replace("\"schema\":", "\"extra\": 1, \"schema\":") })
            Expect<InvalidDataException>(() => PrefixSearchPlan.Read(Encoding.UTF8.GetBytes(mutation)));
        Console.WriteLine($"PASS source-free prefix search, {cases} paired permutation counts and contract checks");
    }
}
