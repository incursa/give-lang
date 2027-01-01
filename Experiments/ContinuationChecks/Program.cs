// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static partial class ContinuationChecks
{
    private static int Main(string[] args)
    {
        string? filter = args switch
        {
            [] => "all",
            ["--filter", "all" or "controls" or "regression" or "regions" or "returns" or "columns" or "model"] => args[1],
            _ => null
        };
        if (filter == null)
        {
            Console.Error.WriteLine("Use --filter controls, regression, regions, returns, columns, model or all.");
            return 2;
        }

        int passed = 0, failed = 0;
        void Test(string name, Action run)
        {
            try
            {
                run();
                Console.WriteLine($"PASS {name}");
                ++passed;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"FAIL {name} | {error.GetType().Name} | {error.Message}");
                ++failed;
            }
        }

        if (filter is "model" or "all") ModelChecks(Test);
        if (filter is "controls" or "all") Controls(Test);
        if (filter is "regression" or "all") Regressions(Test);
        if (filter is "regions" or "all") Regions(Test);
        if (filter is "returns" or "all") WideReturns(Test);
        if (filter is "columns" or "all") ColumnChecks(Test);
        Console.WriteLine($"{filter}: {passed} passed, {failed} failed.");
        return failed == 0 ? 0 : 1;
    }

    private static void Require(bool valid, string detail)
    {
        if (!valid) throw new InvalidOperationException(detail);
    }

    private static T Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static EntryRunner Reopen(EntryPackage package, string entry)
    {
        var bytes = package.Write();
        var restored = EntryPackage.Read(bytes);
        Require(restored.Write().SequenceEqual(bytes), "Entry round trip changed the package.");
        var route = restored.Link([entry], [])[entry];
        return new(route, (_, _) => throw new InvalidOperationException("Unexpected host call."));
    }

    private static void Execute(EntryRunner runner, Func<int, int> expected)
    {
        foreach (bool check in new[] { true, false })
        {
            int visits = 0;
            object Run(int n, int limit, CancellationToken token = default)
            {
                visits = 0;
                var options = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) visits++; });
                return check ? runner.RunChecked([n], token, options) : runner.Run([n], token, options);
            }
            foreach (int n in new[] { 0, 1, 4 })
            {
                object result = Run(n, n);
                Require(result.Equals(expected(n)) && visits == n, $"Input {n} returned {result} with {visits} visits.");
            }
            Reject<IterationLimitException>(() => Run(4, 3));
            Require(visits == 3, "Exhausted iteration budget changed the number of visits.");
            Reject<OperationCanceledException>(() => Run(4, 4, new CancellationToken(true)));
            Require(Run(2, 2).Equals(expected(2)) && visits == 2, "Failed run leaked into the next invocation.");
        }
    }
}
