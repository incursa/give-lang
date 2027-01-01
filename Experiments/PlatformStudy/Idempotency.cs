// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// The transition is pure. Retrying it must never repeat the actual business operation.
internal static class Idempotency
{
    public static async Task CheckAsync()
    {
        var tree = SyntaxTree.ParseText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Idempotency.gv")));
        var result = DataCompiler.BindGive(tree).Plan();
        if (result.Scalar == null) throw new InvalidDataException(string.Join("\n", result.Diagnostics));
        var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(result.Scalar.Write()));

        (bool Accepted, int Next) Decide(int state, int operation, bool strict = false)
        {
            var request = new PublishedRecord("Command", new Dictionary<string, object>
                { ["current"] = state, ["operation"] = operation });
            var decision = (PublishedRecord)(strict ? ScalarRunner.RunChecked(plan, request) : ScalarRunner.Run(plan, request));
            return ((bool)decision.Fields["accepted"], (int)decision.Fields["next"]);
        }

        foreach (bool strict in new[] { true, false })
        {
            for (int state = 0; state < 4; state++)
            {
                if (Decide(state, 0, strict) != (state < 2, state < 2 ? 2 : state) ||
                    Decide(state, 1, strict) != (true, 3) || Decide(state, 2, strict) != (true, 1))
                    throw new Exception($"Incorrect transition from state {state}");
            }
            foreach (var (state, op) in new[] { (-1, 0), (4, 1), (1, -1), (2, 3) })
            {
                try { Decide(state, op, strict); }
                catch (ContractException) { continue; }
                throw new Exception("Accepted invalid transition");
            }
        }

        var rows = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Apply(string key, int operation)
        {
            while (true)
            {
                int observed = rows.GetValueOrDefault(key);
                var transition = Decide(observed, operation);
                if (!transition.Accepted) return false;
                if (observed == 0 ? rows.TryAdd(key, transition.Next) : rows.TryUpdate(key, transition.Next, observed))
                    return true;
            }
        }

        async Task Race(int expected)
        {
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = Enumerable.Range(0, 64).Select(async i =>
            {
                await start.Task;
                return Apply(i % 2 == 0 ? "order" : "ORDER", 0);
            }).ToArray();
            start.SetResult();
            if ((await Task.WhenAll(attempts)).Count(won => won) != expected)
                throw new Exception("Incorrect count of claims");
        }

        await Race(1);
        Apply("Order", 2);
        await Race(1);
        Apply("order", 1);
        await Race(0);
        // The reference API has no attempt ID. A stale failure can reopen a
        // completed key. Preserve that behavior as a negative control.
        Apply("ORDER", 2);
        if (!Apply("order", 0)) throw new Exception("Expected reference behavior for late failure.");
        Console.WriteLine("PASS idempotency test-store transitions, claims 1/1/0 and late failure control");
    }
}
