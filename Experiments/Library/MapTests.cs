// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Monad.Computation;

namespace Monad.Library;

internal static class MapTests
{
    private static void Throws<T>(Action run) where T : Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    public static void Test()
    {
        // Unsigned wrap makes subtraction followed by a zero test an exact
        // equality comparison even at the signed extrema.
        int[] values = [int.MinValue, int.MaxValue, -1, 0, 1, 2, -3];
        var arg = new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
        foreach (int pivot in values)
        {
            var constant = new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: pivot);
            var diff = new Activity(3, Form.Apply, "Sub", "int", [1, 2], [], []);
            var body = Plan.Create([arg, constant, diff,
                new(4, Form.Constant, "Const", "int", [], [], [], Literal: 42),
                new(5, Form.Select, "Select", "int", [3, 1, 4], [], [])], 5);
            string json = MapPlan.Create(body).Write();
            var map = MapPlan.Read(Encoding.UTF8.GetBytes(json));
            var bytes = Cil.EmitMap(map);
            var run = Assembly.Load(bytes).GetType("Monad.Generated.IntegerMap")!.GetMethod("Run")!
                .CreateDelegate<Func<int[], CancellationToken, int[]>>();
            foreach (var source in new[] { Array.Empty<int>(), values, Enumerable.Range(0, 8193).ToArray() })
            {
                var expected = source.Select(x => x == pivot ? 42 : x).ToArray();
                var result = run(source, default);
                if (result == source || !result.SequenceEqual(expected)) throw new Exception("Bad emitted map.");
            }
            Throws<OperationCanceledException>(() => run([], new(true)));
            Throws<ArgumentNullException>(() => run(null!, default));
            Throws<InvalidDataException>(() => Cil.EmitMap(MapPlan.Create(Plan.Create(
                [arg, constant, diff with { Name = "Div" }], 3))));
        }
        WideMaps(arg, values);
        Throws<InvalidDataException>(() => Cil.EmitMap(MapPlan.Unary("host.Read", "int", "int", Effect.Read)));
        Console.WriteLine("PASS direct integer map, signed equality, cancellation and unsupported bodies");
    }

    private static void WideMaps(Activity arg, int[] values)
    {
        // Each pair triples the previous result. Expanding the tree would
        // require three copies per pair, even below the slot threshold.
        List<Activity> nodes = [arg];
        for (int i = 1; i <= 4096; i++)
        {
            int previous = nodes.Count;
            nodes.Add(new(previous + 1, Form.Apply, "Add", "int", [previous, previous], [], []));
            nodes.Add(new(previous + 2, Form.Apply, "Add", "int", [previous + 1, previous], [], []));
            if (i != 4 && nodes.Count != Plan.MaxActivities - 1 && i != 4096) continue;

            var map = MapPlan.Create(Plan.Create([.. nodes], nodes.Count));
            var saved = MapPlan.Read(Encoding.UTF8.GetBytes(map.Write()));
            var type = Assembly.Load(Cil.EmitMap(saved)).GetType("Monad.Generated.IntegerMap")!;
            var item = type.GetMethod("Item", BindingFlags.NonPublic | BindingFlags.Static)!;
            if (item.GetMethodBody()!.GetILAsByteArray()!.Length > 16 * nodes.Count ||
                item.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining))
                throw new Exception("Expected bounded map IL without an inlining request.");
            var run = type.GetMethod("Run")!.CreateDelegate<Func<int[], CancellationToken, int[]>>();
            int scale = 1;
            for (int j = 0; j < i; j++) scale = unchecked(scale * 3);
            if (!run(values, default).SequenceEqual(values.Select(x => unchecked(x * scale))))
                throw new Exception("Incorrect shared map result.");
        }

        int last = nodes.Count;
        void Refuse(Activity final)
        {
            var map = MapPlan.Create(Plan.Create([.. nodes, final], final.Id));
            Throws<InvalidDataException>(() => Cil.EmitMap(map));
        }
        Refuse(new(last + 1, Form.Select, "Select", "int", [1, last, 1], [], []));
        Refuse(new(last + 1, Form.Apply, "Copy", "int", [1], [], [last]));
        foreach (string op in new[] { "Div", "Mod" })
            Refuse(new(last + 1, Form.Apply, op, "int", [last, 1], [], []));
        Console.WriteLine("PASS three shared map graphs and four wide map refusals");
    }
}
