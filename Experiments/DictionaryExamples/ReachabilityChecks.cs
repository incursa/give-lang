// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    [GiveRecord("DeliveryPlan.Depot")] private sealed record Depot(int Code, int[] Connections);
    [GiveRecord("DeliveryPlan.Network")] private sealed record Network(Depot[] Depots, int[] Origins, int[] Orders);
    [GiveRecord("DeliveryPlan.Route")] private sealed record Route(int Position, int Legs, int[] Codes);
    [GiveRecord("DeliveryPlan.Plan")] private sealed record Plan(int[] Dispatch, Route[] Routes);

    private static void Reachability()
    {
        var queue = Source("Queue");
        var graph = Source("Reachability");
        var app = Source("DeliveryPlan");
        var queues = GiveModule.Create("Give.Queues", [queue]);
        var walks = GiveModule.CreateWithImports("Give.Reachability", [graph], [queues], new());
        var pins = GiveModule.ReadMany([Pin(walks), Pin(queues)], new());
        var changed = GiveModule.Create("Give.Queues", [new(queue.Text + "\n", queue.Path)]);
        Reject<InvalidDataException>(() => GiveModule.ReadMany([Pin(walks), Pin(changed)], new()), "Stale pin");
        var model = Compile(Source("WalkCases"), [graph, queue], [walks, queues]);
        CheckWalk(model);

        const string entry = "DeliveryPlan.Schedule";
        var direct = GivePackage.BindComponent<Network, Plan>(entry, [app, graph, queue]);
        var pinned = GivePackage.BindComponent<Network, Plan>(entry, [app], pins);
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(Network network)
            {
                var result = strict ? component.RunChecked(network) : component.Run(network);
                // Extend whole paths one layer at a time. The earliest path
                // to a depot decides its route and its place in dispatch.
                var layer = network.Origins.Distinct().Select(id => new[] { id }).ToList();
                var seen = network.Origins.ToHashSet();
                var paths = new List<int[]>();
                while (layer.Count > 0)
                {
                    paths.AddRange(layer);
                    var next = new List<int[]>();
                    foreach (int[] path in layer)
                    foreach (int id in network.Depots[path[^1]].Connections)
                        if (seen.Add(id)) next.Add([.. path, id]);
                    layer = next;
                }
                int Code(int id) => network.Depots[id].Code;
                Check(result.Dispatch.SequenceEqual(paths.Select(p => Code(p[^1]))), "Dispatch order changed");
                Check(result.Routes.Length == network.Orders.Length, "Delivery count changed");
                for (int i = 0; i < network.Orders.Length; i++)
                {
                    var route = result.Routes[i];
                    int position = paths.FindIndex(p => p[^1] == network.Orders[i]);
                    int[] path = position < 0 ? [] : paths[position];
                    Check(route.Position == position && route.Legs == path.Length - 1 &&
                        route.Codes.SequenceEqual(path.Select(Code)), $"Delivery {i} took the wrong route");
                }
            }

            Compare(new([], [], []));
            Compare(new([new(1, [0])], [], [0]));
            Compare(new([new(11, [2, 1, 2]), new(22, [3]), new(33, [3]), new(44, [0]), new(55, [])],
                [0, 0], [4, 3, 3, 2, 0]));
            Compare(new([new(100, [1]), new(200, [2]), new(300, [3]), new(400, [1, 0])],
                [3, 0, 3], [2, 0, 1, 3]));
            for (int mask = 0; mask < 512; mask++)
            {
                var depots = Enumerable.Range(0, 3).Select(id => new Depot(17 * id - 5,
                    Enumerable.Range(0, 3).Where(to => (mask & (1 << (3 * id + to))) != 0).ToArray())).ToArray();
                Compare(new(depots, [0], [0, 1, 2]));
            }
            var chain = Enumerable.Range(0, 96).Select(i => new Depot(i * 3, [(i + 1) % 96])).ToArray();
            Compare(new(chain, [0], [95, 0, 65, 32]));

            void Invalid(Network network)
            {
                var result = component.TryRun(network, strict);
                Check(result is ScalarResult<Plan>.Failure { Kind: ScalarFailure.Bounds },
                    $"Expected an invalid depot, got {result}");
            }
            foreach (int bad in new[] { int.MinValue, -1, 1, int.MaxValue })
            {
                Invalid(new([new(11, [])], [bad], []));
                Invalid(new([new(11, [bad])], [0], []));
                Invalid(new([new(11, [0, bad])], [0], [0]));
                Invalid(new([new(11, [])], [], [bad]));
                // No origin reaches this row. Its outgoing edges stay dormant.
                Compare(new([new(11, [bad])], [], [0]));
            }
        }
    }

    private static void CheckWalk(EntryPackage model)
    {
        var expect = Expectations(model, "WalkCases", cil: true);
        foreach (int size in new[] { 1, 3, 8, 35 })
        foreach (int id in new[] { 0, size / 2, size - 1 }.Distinct())
        {
            expect("Ring", size, [size, id, 0]);
            expect("Ring", id - 1, [size, id, 1]);
            for (int query = 2; query <= 4; query++) expect("Ring", id, [size, id, query]);
        }
        expect("Ring", ScalarFailure.Bounds, [0, 0, 0]);
        foreach (int bad in new[] { int.MinValue, -1, 3, int.MaxValue })
        for (int query = 1; query <= 4; query++)
            expect("Ring", ScalarFailure.Bounds, [3, bad, query]);

        const ScalarFailure contract = ScalarFailure.Contract;
        expect("Supplied", 1, [-1, 0, 1, 1, 0]);
        expect("Supplied", 2, [-1, 0, 1, 1, 1]);
        expect("Supplied", 0, [-1, 0, 1, 1, 2]);
        expect("Supplied", -1, [-1, 0, 1, -1, 0]);
        expect("Supplied", 0, [-1, 0, 1, -1, 1]);
        foreach (int bad in new[] { int.MinValue, -2, 0, 2, int.MaxValue })
        {
            expect("Supplied", contract, [-1, 0, 1, bad, 0]);
            expect("Supplied", contract, [bad, 0, 1, 1, 2]);
        }
        foreach (int bad in new[] { int.MinValue, -1, 2, int.MaxValue })
            expect("Supplied", contract, [-1, 0, bad, 1, 0]);
        foreach (int bad in new[] { int.MinValue, -1, 1, 2, int.MaxValue })
            expect("Supplied", contract, [-1, bad, 1, 1, 2]);
    }
}
