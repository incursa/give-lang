// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("LocalReferences.FunctionOrder")]
    private sealed record FunctionOrder(int[] Tokens, int[] Positions, int Blocked, int Last);
    [GiveRecord("LocalReferences.CallStep")] private sealed record CallStep(int Id, int Parent, int Distance);
    [GiveRecord("LocalReferences.CallTrace")] private sealed record CallTrace(CallStep[] Steps);
    private sealed record BrowserCase(string[] Functions, int[]? Order, int[]? Blocked,
        int[][] Trace, int? Answer, int? ReachableAnswer);

    private static void CallOrder(Func<string, Input> read, ImmutableArray<SourceText> sources,
        ImmutableArray<GiveModule> libraries)
    {
        const string entry = "LocalReferences.OrderCalls";
        var graph = Source("Dependencies");
        var calls = Source("CallOrder");
        var queue = Source("Queue");
        var walk = Source("Reachability");
        var queues = GiveModule.Create("Give.Queues", [queue]);
        var walks = GiveModule.CreateWithImports("Give.Reachability", [walk], [queues], new());
        var pins = GiveModule.ReadMany([.. libraries.Select(Pin), Pin(GiveModule.Create("Give.Dependencies", [graph])),
            Pin(queues), Pin(walks)], new());
        ImmutableArray<SourceText> all = [.. sources, graph, queue, walk, calls];
        var direct = GivePackage.BindComponent<Input, FunctionOrder>(entry, all);
        var pinned = GivePackage.BindComponent<Input, FunctionOrder>(entry, [sources[0], calls], pins);

        var forward = read("int main(){return B()+B();} int A(){return 1;} int B(){return 2;} int C(){return A();}");
        var records = read("namespace Demo; public int main(){return pick(Pair(1,2));} " +
            "private record Pair { int x; int y; } private int pick(Pair item){return item.x;}");
        var collision = read("int main(){return Aa(BB());} int BB(){return 5;} int Aa(int n){return n;}");
        var circular = read("int A(){return B();} int B(){return A();} int C(){return 3;} int main(){return A();}");
        var recursive = read("int main(){return main();}");
        var unknown = read("int main(){return missing();}");
        var duplicate = read("int f(){return 1;} int f(){return 2;}");
        var imported = read("namespace Demo; import Elsewhere; public int main(){return 0;}");
        var missing = read("int helper(){return 1;}");
        var constructor = read("record main { int item; } int helper(){return 1;}");
        var fixtures = JsonSerializer.Deserialize<BrowserCase[]>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BrowserCalls.json")), JsonSerializerOptions.Web)!;
        var examples = fixtures.Select(sample =>
        {
            var input = read(string.Join("\n", sample.Functions));
            // Every declaration in the shared examples starts with "int name".
            int[] names = input.Rows.Where(r => r.Kind == "Function").Select(r => r.First + 1).ToArray();
            Check(names.Length == sample.Functions.Length && sample.Functions.All(f => f.StartsWith("int ", StringComparison.Ordinal)),
                "Expected one unqualified function per input line");
            if (sample.Blocked is { Length: > 0 } blocked)
                return (input, expected: new FunctionOrder([], [], blocked.Length, names[blocked[^1]]));
            int[] order = sample.Order!;
            Check(order.Order().SequenceEqual(Enumerable.Range(0, names.Length)), "Invalid order fixture");
            return (input, expected: new FunctionOrder(order.Select(id => names[id]).ToArray(),
                Enumerable.Range(0, names.Length).Select(i => Array.IndexOf(order, i)).ToArray(), 0, -1));
        }).ToArray();
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(Input input, int[] tokens, int[] positions, int blocked = 0, int last = -1)
            {
                var order = strict ? component.RunChecked(input) : component.Run(input);
                Check(order.Tokens.SequenceEqual(tokens) && order.Positions.SequenceEqual(positions)
                    && order.Blocked == blocked && order.Last == last,
                    $"Unexpected order [{string.Join(",", order.Tokens)}], positions [{string.Join(",", order.Positions)}], " +
                    $"blocked {order.Blocked}, last {order.Last} for {input.Source}");
            }
            // Expected values are declaration name token numbers, not character offsets.
            Compare(forward, [16, 25, 34, 1], [3, 0, 1, 2]);
            Compare(records, [34, 5], [1, 0]);
            Compare(collision, [15, 24, 1], [2, 0, 1]);
            Compare(circular, [], [], 3, 32);
            Compare(recursive, [], [], 1, 1);
            Compare(missing, [1], [0]);
            foreach (var (input, expected) in examples)
                Compare(input, expected.Tokens, expected.Positions, expected.Blocked, expected.Last);
            foreach (var invalid in new[] { unknown, duplicate, imported, forward with { Rows = [] } })
            {
                var result = component.TryRun(invalid, strict);
                Check(result is ScalarResult<FunctionOrder>.Failure { Kind: ScalarFailure.Contract },
                    $"Expected refusal for {invalid.Source}, got {result}");
            }
        }

        const string trace = "LocalReferences.TraceCalls";
        var fromSource = GivePackage.BindComponent<Input, CallTrace>(trace, all);
        var fromPins = GivePackage.BindComponent<Input, CallTrace>(trace, [sources[0], calls], pins);
        foreach (var component in new[] { fromSource, fromPins })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(Input input, params CallStep[] steps)
            {
                var actual = strict ? component.RunChecked(input) : component.Run(input);
                Check(actual.Steps.SequenceEqual(steps),
                    $"Unexpected trace [{string.Join(", ", actual.Steps.AsEnumerable())}] for {input.Source}");
            }
            Compare(forward, new(0, -1, 0), new(2, 0, 1));
            Compare(records, new(0, -1, 0), new(1, 0, 1));
            Compare(collision, new(0, -1, 0), new(1, 0, 1), new(2, 0, 1));
            Compare(circular, new(3, -1, 0), new(0, 3, 1), new(1, 0, 2));
            Compare(recursive, new CallStep(0, -1, 0));
            for (int i = 0; i < fixtures.Length; i++)
                Compare(examples[i].input, fixtures[i].Trace.Select(t => new CallStep(t[0], t[1], t[2])).ToArray());
            foreach (var invalid in new[] { missing, constructor, unknown, duplicate, imported, forward with { Rows = [] } })
            {
                var result = component.TryRun(invalid, strict);
                Check(result is ScalarResult<CallTrace>.Failure { Kind: ScalarFailure.Contract },
                    $"Expected trace refusal for {invalid.Source}, got {result}");
            }
        }

        foreach (var fixture in fixtures)
        {
            var live = fixture.Trace.Select(row => row[0]).ToHashSet();
            Check(live.Count == fixture.Trace.Length && live.All(i => i >= 0 && i < fixture.Functions.Length),
                "Repeated or missing declaration in trace");
            if (fixture.Blocked?.Any(live.Contains) == true) continue;
            var selection = string.Join("\n", fixture.Functions.Where((_, i) => live.Contains(i)));
            var program = new GivePackage([new SourceText(selection, "Selected.gv")], entries: ["Selected.main"]);
            var expect = Expectations(EntryPackage.Read(program.Model.Write()), "Selected", cil: true);
            expect("main", fixture.ReachableAnswer ?? fixture.Answer!.Value, []);
        }
    }
}
