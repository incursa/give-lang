// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

// These are two descriptions of each small program. The left side specifies
// demand and value directly. Only the right side constructs a Give plan.
// A string is one strict join, successive strings are success prerequisites.
internal sealed record Case(string Name, int Seed, string[] Groups, int Value, LinkedEntry Entry)
{
    internal const string Sites = "ABCW";
    internal static int Bit(char site) => 1 << Sites.IndexOf(site);

    internal int Response(char site) => site switch
    {
        'A' => Seed, 'B' => 3, 'C' => 7, 'W' => 11, _ => throw new InvalidOperationException()
    };

    internal (string[] Groups, char Failure) Expected(int faults)
    {
        for (int i = 0; i < Groups.Length; i++)
            foreach (char site in Groups[i])
                if ((faults & Bit(site)) != 0) return (Groups[..(i + 1)], site);
        return (Groups, default);
    }

    private const string Main = "Probe.Run";
    private const string Pair = "record.Pair.left.int.right.int@unit.Probe";
    private static Activity Arg(int id) =>
        new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);
    private static Activity Read(int id, char name) => Op(id, "host." + name, 1) with { Effect = Effect.Read };
    private static Activity Write(int id) =>
        Op(id, "host.W") with { Effect = Effect.Ordered, Resource = "orders" };
    private static Activity Select(int id, int flag, int yes, int no) =>
        new(id, Form.Select, "Select", "int", [flag, yes, no], [], []);
    private static Activity Record(int id, int left, int right) =>
        Op(id, "Record", left, right) with { Type = Pair };

    private static LinkedEntry Link(Activity[] activities, int result, params NamedPlan[] helpers)
    {
        var package = new EntryPackage([new(Main, Plan.Create([.. activities], result)), .. helpers], [Main]);
        var copy = EntryPackage.Read(package.Write());
        var bindings = activities.Where(a => a.Name.StartsWith("host.", StringComparison.Ordinal))
            .Select(a => a.Effect == Effect.Ordered
                ? new HostBinding(new(a.Name, [], "int", Effect.Ordered, "orders"), "receiver")
                : new HostBinding(new(a.Name, ["int"], "int", Effect.Read)));
        return copy.Link([Main], [.. bindings])[Main];
    }

    internal static IEnumerable<Case> All()
    {
        foreach (string order in Permute("ABC"))
        {
            int x = order[0] - 'A' + 1, y = order[1] - 'A' + 1, z = order[2] - 'A' + 1;
            var via = new NamedPlan("Probe.Sum", Plan.Create([Arg(1), Arg(2), Arg(3),
                Op(4, "Add", x, y), Op(5, "Add", 4, z)], 5));
            yield return new("permuted alias " + order, 1, [order], 11, Link([
                Arg(1), Read(2, 'A'), Read(3, 'B'), Read(4, 'C'), Op(5, "call.Probe.Sum", 2, 3, 4)], 5, via));
        }
        var first = new NamedPlan("Probe.First", Plan.Create([Arg(1), Arg(2)], 1));
        yield return new("unused alias", 1, ["B"], 3, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Op(4, "call.Probe.First", 3, 2)], 4, first));
        yield return new("shared under two parents", 1, ["BAC"], 12, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Read(4, 'C'), Op(5, "Add", 3, 2),
            Op(6, "Add", 2, 4), Op(7, "Add", 5, 6)], 7));
        yield return new("repeated operand", 1, ["A"], 2, Link([
            Arg(1), Read(2, 'A'), Op(3, "Add", 2, 2)], 3));
        yield return new("lazy field", 1, ["B"], 3, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Record(4, 2, 3), Op(5, "Field.1", 4)], 5));
        yield return new("field and alias", 1, ["BA"], 4, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Record(4, 2, 3),
            Op(5, "Field.1", 4), Op(6, "Add", 5, 2)], 6));
        yield return new("whole prerequisite", 1, ["BA", "C"], 7, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Record(4, 3, 2), Read(5, 'C') with { After = [4] }], 5));
        yield return new("write prerequisite", 1, ["BA", "W"], 11, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Write(4) with { After = [3, 2] }], 4));
        yield return new("independent root", 1, ["BAW"], 4, Link([
            Arg(1), Read(2, 'A'), Read(3, 'B'), Op(4, "Add", 3, 2), Write(5)], 4));
        foreach (int seed in new[] { 0, 1 })
        {
            yield return new("selected " + seed, seed, ["A", seed == 1 ? "B" : "C"], seed == 1 ? 3 : 7, Link([
                Arg(1), Read(2, 'A'), Read(3, 'B') with { Guards = [2] }, Read(4, 'C') with { Guards = [-2] },
                Select(5, 2, 3, 4)], 5));
            yield return new("ready result " + seed, seed, seed == 1 ? ["W"] : [], seed, Link([
                Arg(1), Write(2) with { Guards = [1] }], 1));
        }
    }

    internal static IEnumerable<string> Permute(string order)
    {
        if (order.Length == 0) yield return "";
        for (int i = 0; i < order.Length; i++)
            foreach (var tail in Permute(order.Remove(i, 1))) yield return order[i] + tail;
    }
}
