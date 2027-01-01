// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Reflection;
using Monad.Compiler;

namespace Monad.Library;

public static partial class CilTests
{
    // Compare independently calculated values, ordinary memoized getters,
    // and the optimized body. A serial read of an int parameter is a total
    // prerequisite, forcing a getter control without altering the value.
    private static void ConditionalIntegers()
    {
        var random = new Random(31259);
        var functions = new List<LibraryFunction>();
        var pair = new List<LibraryFunction>();
        List<DataNode> nodes = [];
        void Begin()
        {
            nodes.Clear();
            nodes.Add(new(1, "Parameter", TextKind.Int, [], default) { Literal = 0 });
            nodes.Add(new(2, "Parameter", TextKind.Int, [], default) { Literal = 1 });
        }
        int Add(string op, params int[] inputs)
        {
            nodes.Add(new(nodes.Count + 1, op, TextKind.Int, [.. inputs], default));
            return nodes.Count;
        }
        void Capture(string name)
        {
            var body = new LibraryFunction(name, ["x", "y"], [TextKind.Int, TextKind.Int], TextKind.Int,
                new([.. nodes], nodes.Count));
            pair.Add(body);
            functions.Add(body);
            functions.Add(body with
            {
                Name = name + "Control",
                Graph = new(body.Graph.Nodes.SetItem(nodes.Count - 1, nodes[^1] with { After = [1] }), nodes.Count)
            });
        }

        // The expanded expression exceeds 2^254 occurrences. Its value is
        // always y, regardless of the selector. One helper per shared choice.
        Begin();
        while (nodes.Count < 256) Add("Select", 1, nodes.Count, nodes.Count);
        Capture("Diamonds");
        var largest = Cil.DescribeBody(LibraryPlanning.Create(pair[0]));
        Check(largest.Strategy == Cil.Body.IntegerRegions && largest.SharedSlots.Length == 253);
        Check(BigInteger.Parse(largest.ExpandedOccurrences) == 3 * (BigInteger.One << 254) - 2);

        // Difference folding and tail-return shortcuts must stop at a shared
        // copy. Each arm has a value with an explicit signed guard.
        Begin();
        for (int j = 0; j < 18; j++)
        {
            int delta = Add("Copy", Add("Sub", nodes.Count, 1));
            int left = Add("Add", delta, 2);
            nodes[^1] = nodes[^1] with { Guards = [delta] };
            int right = Add("Mul", delta, 1);
            nodes[^1] = nodes[^1] with { Guards = [-delta] };
            Add("Select", delta, left, right);
        }
        Capture("Aliases");

        // All 254 choices are independent of the others' results on one
        // path. A large direct method needs no shared helper or getter frame.
        Begin();
        while (nodes.Count < 256) Add("Select", 1, nodes.Count, 1);
        Capture("Tail");
        Check(Cil.ChooseBody(LibraryPlanning.Create(pair[^1])).Reason == "conditional-dag");

        // Include conditional producers shared as predicates, ordinary value
        // operands and tail results, plus joins and wrapping signed extremes.
        string[] binary = ["Add", "Sub", "Mul", "Less"];
        for (int seed = 0; seed < 21; seed++)
        {
            Begin();
            int count = 42 + 9 * seed;
            while (nodes.Count < count)
            {
                int last = nodes.Count;
                int Earlier() => random.Next(1, last + 1);
                switch (random.Next(8))
                {
                    case 0: Add("Copy", last); break;
                    case 1: Add("Select", last, Earlier(), Earlier()); break;
                    case 2: Add("Select", Earlier(), last, Earlier()); break;
                    case 3: Add("Select", Earlier(), Earlier(), last); break;
                    case 4: Add("Select", Earlier(), last, last); break;
                    default: Add(binary[random.Next(binary.Length)], last, Earlier()); break;
                }
            }
            Capture("Generated" + seed);
        }

        byte[] image = Cil.Emit("Regions", "Test.Branches", [.. functions]);
        Check(image.SequenceEqual(Cil.Emit("Regions", "Test.Branches", [.. functions])));
        var api = Assembly.Load(image).GetType("Test.Branches")!;
        CheckBodies(api, functions);
        Func<int, int, int> Bind(string key) => api.GetMethod(key)!.CreateDelegate<Func<int, int, int>>();
        int[] edges = [int.MinValue, int.MaxValue, -65537, -1, 0, 1, 65537];
        int comparisons = 0;
        foreach (var f in pair)
        {
            var choice = Cil.ChooseBody(LibraryPlanning.Create(f));
            Check(choice.Strategy is Cil.Body.IntegerRegions or Cil.Body.IntegerStack);
            Check(!choice.InlineHint);
            var control = Bind(f.Name + "Control");
            var actual = Bind(f.Name);
            var region = api.GetNestedType($"<{f.Name}>Regions", BindingFlags.NonPublic);
            var helpers = region?.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance |
                BindingFlags.DeclaredOnly) ?? [];
            int size = helpers.Append(api.GetMethod(f.Name)!).Sum(m => m.GetMethodBody()!.GetILAsByteArray()!.Length);
            // Include the entry, Run and all helper bodies in the linear bound.
            Check(size <= 80 * f.Graph.Nodes.Length);
            void Compare(int x, int y)
            {
                int expected = IntegerOracle(f.Graph, x, y);
                if (actual(x, y) != expected || control(x, y) != expected)
                    throw new Exception($"Wrong conditional result for {f.Name}({x}, {y}).");
                comparisons++;
            }
            foreach (int x in edges) foreach (int y in edges) Compare(x, y);
            for (int i = 0; i < 512; i++)
                Compare((int)random.NextInt64(int.MinValue, int.MaxValue + 1L),
                    i % 4 == 0 ? 0 : (int)random.NextInt64(int.MinValue, int.MaxValue + 1L));
        }
        var aliases = Bind("Aliases");
        Parallel.For(0, 512, i => Check(aliases(i - 256, i) == IntegerOracle(pair[1].Graph, i - 256, i)));
        Console.WriteLine($"PASS {pair.Count} conditional DAGs, {comparisons} three-way checks and 512 concurrent calls");
    }

    // Evaluate these total, wrapping fixtures in topological order. This
    // oracle uses neither the emitter's reachability nor its sharing analysis.
    private static int IntegerOracle(DataGraph graph, int x, int y)
    {
        Span<int> v = stackalloc int[graph.Nodes.Length + 1];
        v[1] = x;
        v[2] = y;
        foreach (var n in graph.Nodes.AsSpan()[2..])
        {
            var s = n.Inputs;
            if (!n.Guards.IsEmpty && (v[Math.Abs(n.Guards[0])] != 0) != (n.Guards[0] > 0)) continue;
            v[n.Id] = n.Op switch
            {
                "Add" => unchecked(v[s[0]] + v[s[1]]),
                "Sub" => unchecked(v[s[0]] - v[s[1]]),
                "Mul" => unchecked(v[s[0]] * v[s[1]]),
                "Less" => v[s[0]] < v[s[1]] ? 1 : 0,
                "Copy" => v[s[0]],
                "Select" => v[s[0]] != 0 ? v[s[1]] : v[s[2]],
                _ => throw new Exception(n.Op)
            };
        }
        return v[graph.Result];
    }
}
