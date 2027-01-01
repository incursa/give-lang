// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using Monad.Computation;

namespace Monad.PlanRunner;

internal static class Checks
{
    public static async Task Run(Plan pause, Plan words)
    {
        static void Check(bool ok)
        {
            if (!ok) throw new Exception("Reference plan invariant failed.");
        }
        string json = PlanDocument.Write([new("Pause", pause)]);
        var plan = PlanDocument.Read(System.Text.Encoding.UTF8.GetBytes(json)).Single().Plan;
        Check(plan.Roots.SequenceEqual([7, 6]) && plan.Steps[5].Previous == 5);
        foreach (bool removeRoot in new[] { false, true })
        {
            var tree = JsonNode.Parse(json)!;
            var p = tree["exports"]![0]!["plan"]!;
            if (removeRoot) p["roots"]!.AsArray().RemoveAt(1);
            else p["steps"]![5]!["previous"] = 4;
            try { PlanDocument.Read(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(tree)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Forged ordering evidence accepted.");
        }
        int writes = 0;
        var hold = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new Dictionary<string, Binding>
        {
            ["host.WriteLine"] = new(["text"], "int", Effect.Ordered, "terminal", (_, _) =>
                Task.FromResult<object>(++writes)),
            ["host.ReadLine"] = new(["text"], "text", Effect.Read, null, (_, _) => hold.Task)
        };
        object[] args = ["press", "stdin", "done"];
        try { await Interpreter.Run(plan, args, bindings); throw new Exception("Accepted wrong host effect."); }
        catch (InvalidDataException) { Check(writes == 0); }
        bindings["host.ReadLine"] = bindings["host.ReadLine"] with { Effect = Effect.Ordered, Resource = "terminal" };
        var result = Interpreter.Run(plan, args, bindings);
        Check(writes == 1 && !result.IsCompleted);
        hold.SetResult("ignored");
        Check((int)await result == 1 && writes == 2);
        Console.WriteLine("PASS plan round trip, forged edges, host preflight and ignored input");
        string text = PlanDocument.Write([new("Words", words)]);
        var restored = PlanDocument.Read(System.Text.Encoding.UTF8.GetBytes(text)).Single().Plan;
        var lines = new List<string>();
        bindings["host.WriteLine"] = bindings["host.WriteLine"] with
        {
            Invoke = (values, _) => { lines.Add((string)values[0]); return Task.FromResult<object>(1); }
        };
        Check(restored.TextBytes == 14 && !restored.ReachableSlots().Contains(2));
        Check((string)await Interpreter.Run(restored, [], bindings) == "" && lines.SequenceEqual(["💡e\u0301\0"]));
        Console.WriteLine("PASS terminal string payload, unused occurrence and successful predecessor");
    }
}
