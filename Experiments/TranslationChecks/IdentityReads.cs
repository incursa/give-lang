// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace TranslationChecks;

internal sealed record IdentityRead(string Entry, string Body, int Slot, int Count, int Low, int High, string Operation);

internal sealed partial class DemandGraph
{
    // Operate on the reloaded graphs only. No proof library or compiler facts.
    private sealed record Site(string Body, int Slot, Guard[] Guards);
    private readonly Dictionary<Node, Site> sites = [];
    internal List<IdentityRead> Reads { get; } = [];
    private readonly Dictionary<ByteConstant, Column?> columns = [];
    private readonly Dictionary<Node, Interval> intervals = [];
    private readonly record struct Interval(long Low, long High);
    private sealed record Column(int[] Cells, Interval Range);

    private Column? Inspect(ByteConstant data)
    {
        Debit(data.Length); // hashing and equality
        if (columns.TryGetValue(data, out var known)) return known;
        // A full logical column debit for each codec use bounds this scan
        // independently of whether the codec internally scans every cell.
        Debit(data.Length);
        var bytes = data.ToArray();
        void Charge(long n) => Debit(checked((int)n));
        try
        {
            int count = OwnedColumn.Count("int", bytes, Charge);
            if (count is < 1 or > 256) return columns[data] = null;
            Spend(count);
            int[] cells = new int[count];
            int low = int.MaxValue, high = int.MinValue;
            for (int i = 0; i < count; i++)
            {
                int n = (int)OwnedColumn.Get("int", bytes, i, Charge);
                cells[i] = n;
                low = Math.Min(low, n);
                high = Math.Max(high, n);
            }
            return columns[data] = new(cells, new(low, high));
        }
        catch (InvalidDataException) { return columns[data] = null; }
    }

    // Only constrain successful results. Failure, evaluation order, and the
    // producer's identity must still match in the two residual demand graphs.
    private Interval Range(Node node, int depth = 0)
    {
        Need(depth < 96, "range depth");
        Spend(1);
        if (intervals.TryGetValue(node, out var cached)) return cached;
        var c = node.Children;
        Interval At(int i) => Range(c[i], depth + 1);
        Interval result = new(int.MinValue, int.MaxValue);
        switch (node.Op)
        {
            case "#" when node.Number is int n: result = new(n, n); break;
            case "+guard": case "-guard": result = At(1); break;
            case "select":
                var x = At(1);
                var y = At(2);
                result = new(Math.Min(x.Low, y.Low), Math.Max(x.High, y.High));
                break;
            case "Sub" when node.Type == "int":
                var a = At(0);
                var b = At(1);
                long low = Math.Max(int.MinValue, a.Low - b.High);
                long high = Math.Min(int.MaxValue, a.High - b.Low);
                if (low <= high) result = new(low, high);
                break;
            case "ColumnGet.int":
                // Every successful read belongs to this envelope regardless
                // of address. This is not permission to erase the inner get.
                var source = c[0];
                while (source.Op is "+guard" or "-guard") { Spend(1); source = source.Children[1]; }
                if (source.Data is { } data && Inspect(data) is { } table) result = table.Range;
                break;
        }
        return intervals[node] = result;
    }

    // Peel guards only after the same cells have succeeded in this direction.
    private Node Settled(Node node, List<Guard> path)
    {
        while (node.Op is "+guard" or "-guard")
        {
            Spend(1 + path.Count);
            if (!path.Contains(new Guard(node.Children[0], node.Op == "+guard"))) break;
            node = node.Children[1];
        }
        return node;
    }

    private static bool Binary(Node n) => n.Op is "Add" or "Sub" or "Mul";
    private static bool Arithmetic(Node n) => n.Type == "int" && (n.Op == "Copy" || Binary(n));

    // Interpret only strict int operations, literals and a single repeated
    // producer. Compare the producer itself in the ordinary graph bijection.
    private Node? CheckRows(Node read, Node rhs, Site target, int[] cells, Dictionary<Node, Node> reverse)
    {
        List<Guard> path = [.. target.Guards];
        Node? producer = null;
        HashSet<Node> interior = [];
        int Evaluate(Node n, int row, int level)
        {
            Need(level < 96, "expression depth");
            Spend(1);
            // The first matching operation only nominates a candidate. Its
            // full graph must still match the original index or we abstain.
            if (level > 0 && n.Op == read.Children[1].Op) producer ??= n;
            if (n == producer) return row;
            n = Settled(n, path);
            if (n.Number is int literal) return literal;
            Need(Arithmetic(n), "unmatched row operand");
            // An introduced intermediate must not double as a retained cell.
            if (level > 0 && interior.Add(n)) Need(reverse.TryAdd(n, read), "shared row expression");
            int a = Evaluate(n.Children[0], row, level + 1);
            int b = n.Op == "Copy" ? 0 : Evaluate(n.Children[1], row, level + 1);
            return checked((int)CheckedInteger.Apply(n.Op, "int", a, b));
        }

        try
        {
            for (int row = 0; row < cells.Length; row++)
                if (Evaluate(rhs, row, 0) != cells[row]) return null;
        }
        catch (OverflowException) { return null; }
        return producer;
    }

    private (Node, Node)? Replacement(string entry, Node operation, Node rhs, Site target,
        Dictionary<Node, Node> reverse)
    {
        if (!sites.TryGetValue(operation, out var site)) return null;
        var (body, slot, guards) = site;
        var c = operation.Children;
        List<Guard> path = [.. guards];
        if (Binary(operation))
        {
            // With one literal these three operations are affine. Fixing both
            // int endpoints proves identity and excludes intermediate overflow
            // for this single operation. Still match the other operand exactly.
            for (int i = 0; i < 2; i++)
            {
                if (Settled(c[1 - i], path).Number is not int k) continue;
                long At(int x) => CheckedInteger.Apply(operation.Op, "long", i == 0 ? x : k, i == 0 ? k : x);
                if (At(int.MinValue) == int.MinValue && At(int.MaxValue) == int.MaxValue)
                    return (c[i], rhs.Children[0]);
            }
            return null;
        }

        if (Settled(c[0], path).Data is not { } bytes || Inspect(bytes) is not { } table) return null;
        var index = c[1];
        var (low, high) = Range(index);
        path.Clear();
        foreach (var guard in guards)
        {
            Narrow(guard.Test, guard.Positive, 0);
            path.Add(guard);
        }
        if (low < 0 || high >= table.Cells.Length || low > high ||
            CheckRows(operation, rhs, target, table.Cells, reverse) is not { } producer) return null;
        Reads.Add(new(entry, body, slot, table.Cells.Length, (int)low, (int)high, rhs.Op));
        return (index, producer);

        void Narrow(Node test, bool positive, int level)
        {
            Need(level < 96, "predicate depth");
            Spend(1);
            var t = Settled(test, path);
            if (t.Op is "Flag" or "Truth")
            {
                Narrow(t.Children[0], positive, level + 1);
                return;
            }
            if (t.Op == "select")
            {
                var selector = t.Children[0];
                var yes = t.Children[1];
                var no = t.Children[2];
                // With the exact same predicate cell, a true conjunction
                // Select(Flag(p),q,p) must take q. Dually, a false disjunction
                // Select(Flag(p),p,q) must take q. Never assume both arms ran.
                bool take;
                if (selector.Op == "Flag" && selector.Children[0] == (positive ? no : yes))
                    take = positive;
                else if (Settled(yes, path).Number is int a && (a != 0) != positive) take = false;
                else if (Settled(no, path).Number is int b && (b != 0) != positive) take = true;
                else return;
                Narrow(selector, take, level + 1);
                path.Add(new(selector, take));
                Narrow(take ? yes : no, positive, level + 1);
                path.RemoveAt(path.Count - 1);
                return;
            }
            if (t.Children is not [var operand, var right] || operand != index) return;
            var limit = Settled(right, path);
            // Count remains a demanded operation on both sides. Only use
            // the exact bytes already validated for this replacement.
            if (positive && t.Op == "Less" && limit.Op == "ColumnCount.int" &&
                Settled(limit.Children[0], path).Data is { } counted)
            {
                Debit(counted.Length);
                if (bytes.Equals(counted)) high = Math.Min(high, table.Cells.Length - 1);
                return;
            }
            if (limit.Number is not int n) return;
            switch (t.Op, positive)
            {
                case ("Less", true): case ("AtLeast", false): high = Math.Min(high, (long)n - 1); break;
                case ("Less", false): case ("AtLeast", true): low = Math.Max(low, n); break;
                case ("Greater", true): case ("AtMost", false): low = Math.Max(low, (long)n + 1); break;
                case ("Greater", false): case ("AtMost", true): high = Math.Min(high, n); break;
            }
        }
    }
}
