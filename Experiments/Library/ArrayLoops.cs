// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Library;

// A target-independent description of finite private columns. Node identity
// preserves sharing across inlined calls. No source names or wire hints.
internal sealed partial class ArrayLoops
{
    internal sealed class Node(string op, Node[] args, int number = 0, ulong mask = 0)
    {
        internal readonly string Op = op;
        internal readonly Node[] Args = args;
        internal readonly int Number = number;
        internal readonly ulong Mask = mask;
        internal int Readers;
        internal bool FeedsMap;
        internal Node? Parent => Args[0].Value.Op == "Size" ? Args[0].Value.Args[0].Value : null;
        internal Node? Filter => Args.Length == 4 ? Args[3] : null;
        // A direct fold has no intermediate column and pays no column header.
        internal bool Direct;
        internal int Capacity => Direct ? Monad.Runtime.Library.MaxUnits : ColumnOperation.Capacity(Number == 8 ? "ulong" : "int");
        internal bool Pipeline => Direct || Filter != null || Parent != null;

        // A materialized predecessor starts a new streaming segment.
        internal Node[] Stages()
        {
            var stages = new Stack<Node>();
            for (Node? n = this; n != null && (n == this || n.Materialize == null); n = n.Parent)
                stages.Push(n);
            return stages.ToArray();
        }

        internal bool Ordered;
        internal bool CheckSum;
        internal string? Materialize;
        internal Node Value
        {
            get
            {
                var n = this;
                while (n.Op == "Then") n = n.Args[^1];
                return n;
            }
        }
    }

    internal readonly Node Result;
    internal readonly int Arity;
    internal readonly List<Node> Columns = [];
    private readonly Dictionary<string, Plan> functions;
    private int remaining = 4096;
    private static InvalidDataException Refuse(string detail) =>
        new($"GV3010: array CIL requires pure bounded map and reduction loops ({detail}).");

    internal ArrayLoops(EntryPackage package)
    {
        if (package.Exports is not [var name] || package.Library != null || package.RecordResults.Count != 0)
            throw Refuse("one entry without external bindings");
        var entry = package.Analyze(name);
        Arity = entry.Inputs.Length;
        if (Arity is < 1 or > 8 || entry.Inputs.Any(x => x != "bytes") ||
            entry.Output != "int" || entry.Requirements.Length != 0)
            throw Refuse("one to eight bytes inputs and an int result");
        functions = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        foreach (var p in functions.Values)
        {
            if (p.Result != p.Steps.Length || p.Roots is not [var root] || root != p.Result)
                throw Refuse("additional completion roots");
            foreach (var s in p.Steps)
                if (s.Activity.Effect != Effect.Pure || s.Previous != null || !s.Predecessors.IsDefaultOrEmpty ||
                    !s.Activity.Groups.IsDefaultOrEmpty) throw Refuse("resource dependency");
        }
        Result = Expand(entry.Plan, [.. Enumerable.Range(0, Arity).Select(i => new Node("Input", [], i))], false);
        if (Columns.Count == 0 || Columns.Any(c => c.Readers == 0)) throw Refuse("unconsumed column");
        var seen = new HashSet<Node>();
        var pending = new Stack<Node>();
        pending.Push(Result);
        while (pending.TryPop(out var node))
            if (seen.Add(node))
                for (int i = 0; i < node.Args.Length; i++)
                {
                    var child = node.Args[i];
                    // An observed length outside the consumer loop needs a real count.
                    if (child.Op == "Size" && !(i == 0 && node.Op is "Map" or "Sum"))
                        child.Args[0].Value.Materialize = "observed length";
                    pending.Push(child);
                }
        foreach (var c in Columns)
        {
            if (!seen.Contains(c)) throw Refuse("unreachable column");
            if (c.Ordered) c.Materialize = "completion dependency";
            else if (c.Readers != 1) c.Materialize = "shared column";
        }
    }

    private Node Expand(Plan plan, Node[] args, bool step)
    {
        if ((remaining -= plan.Steps.Length) < 0 || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw Refuse("expansion limit");
        var rows = new Rows(plan);
        var slots = new Node[rows.Count + 1];
        bool paired = !step && args is [{ Op: "Input" }, { Op: "Input" }] && Paired(rows);
        for (int i = 1; i <= rows.Count; i++)
        {
            var a = rows[i];
            if (paired && i is >= 3 and <= 14) continue;
            if (step) CheckGuard(rows, i);
            if (!step && !a.Guards.IsEmpty || step && !a.After.IsEmpty ||
                paired && i > 14 && a.After is not [14] && !a.After.IsEmpty)
                throw Refuse("conditional or ordered step");
            if (paired && a.Inputs.Any(id => id is >= 3 and <= 14)) throw Refuse("escaping guard");
            if ((remaining -= a.Inputs.Length + a.After.Length) < 0) throw Refuse("dependency limit");
            Node[] x = [.. a.Inputs.Select(id => slots[id])];
            Node n;
            if (a.Form == Form.Argument) n = args[a.Literal!.Value];
            else if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                var fn = functions[a.Name[5..]];
                if (step && a.Type == "ulong" && x is [{ Op: "Input" }, { Op: "Mul", Args: [{ Op: "Index" }, { Op: "Const", Number: 8 }] }]
                    && WordReader(new(fn), out bool big))
                    n = new(big ? "Big" : "Little", [x[0]]);
                else n = Expand(fn, x, step);
            }
            else if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal))
            {
                var body = functions[a.Name[8..]];
                if (step && x.Length == 3 &&
                    PopCountLowering.TryMask(a, rows[a.Inputs[0]], rows[a.Inputs[1]], rows[a.Inputs[2]], body, out ulong mask)
                    && x[1] is { Op: "Const", Number: 0 })
                    n = new("Bits", [x[2]], mask: mask);
                else if (!step) n = Loop(x, body, paired ? args : []);
                else throw Refuse("nested iteration");
            }
            else n = (a.Name, x) switch
            {
                ("Const", []) when a.Type == "int" => new("Const", [], a.Literal!.Value),
                ("Bytes", []) when a.Bytes != null && !step => Empty(a.Bytes),
                ("Copy" or "Record" or "Field.0", [var v]) => v,
                ("ByteCount", [{ Op: "Input" }]) when !step => new("Length", x),
                ("Div", [{ Op: "Length" }, { Op: "Const", Number: 8 }]) when !step => new("Words", x),
                ("Add", [_, _]) when !step && a.Type == "int" => new("Add", x),
                ("ColumnCount.int" or "ColumnCount.ulong", [var data]) when !step && data.Value.Op == "Map"
                    && SamePort(a.Name, data.Value) => new("Size", x),
                ("Truth", [{ Op: "Const", Number: 0 }]) when step => new("False", []),
                ("Slice", [{ Op: "Input" }, { Op: "Index" }, { Op: "Const", Number: 1 }]) when step => new("Slice", x),
                ("ByteAt", [{ Op: "Slice" } slice, { Op: "Const", Number: 0 }]) when step => new("Byte", [slice.Args[0]]),
                ("Add" or "Sub" or "Mul" or "Div" or "BitAnd" or "BitOr" or "BitXor", [_, _]) when step => new(a.Name, x),
                ("Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different", [_, _])
                    when step => new(a.Name, x),
                ("Flag", [var test]) when step && Comparison(test) => test,
                ("Select", [var test, { Op: "Const", Number: 1 }, { Op: "Const", Number: 0 }])
                    when step && Comparison(test) => test,
                ("Select", [var test, { Op: "Append", Number: 4, Args: [var item] }, { Op: "State" }])
                    when step && Comparison(test) => new("Append", [item, test], 4),
                ("Select", [var test, { Op: "State" }, { Op: "Append", Number: 4, Args: [var item] }])
                    when step && Comparison(test) => new("Append", [item, Invert(test)], 4),
                ("ColumnGet.int" or "ColumnGet.ulong", [var data, { Op: "Index" }]) when step &&
                    data.Value.Op == "Map" && SamePort(a.Name, data.Value) => new("Item", [data]),
                ("ColumnAppend.int" or "ColumnAppend.ulong", [{ Op: "State" }, var item]) when step =>
                    new("Append", [item], a.Name == "ColumnAppend.int" ? 4 : 8),
                ("Select", [var t, { Op: "False" }, { Op: "False" }]) when step && Comparison(t) =>
                    new("Continue", [t]),
                ("Select", [var t, { Op: "State" }, { Op: "Add", Args: [{ Op: "State" }, var term] }])
                    when step && Comparison(t) => new("FilteredSum", [term, Invert(t), t]),
                ("Select", [var t, { Op: "Add", Args: [{ Op: "State" }, var term] }, { Op: "State" }])
                    when step && Comparison(t) => new("FilteredSum", [term, t, t]),
                ("IterationResult" or "BlockResult", [{ Op: "Continue", Args: [var t] }, { Op: "FilteredSum" } sum])
                    when step && sum.Args[2] == t => sum,
                ("IterationResult" or "BlockResult", [{ Op: "False" }, var next]) when step => next,
                _ => throw Refuse(a.Name)
            };
            if (!paired && !a.After.IsEmpty)
            {
                var prior = a.After.Select(id => slots[id]).ToArray();
                foreach (var dep in prior)
                    if (dep.Value.Op == "Map") dep.Value.Ordered = true;
                n = new("Then", [.. prior, n]);
            }
            slots[i] = n;
        }
        return paired ? new("Then", [new("Pair", args), slots[plan.Result]]) : slots[plan.Result];
    }

    private static bool Comparison(Node n) =>
        n.Op is "Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different";

    private static Node Invert(Node n) => new(n.Op switch
    {
        "Less" => "AtLeast", "AtLeast" => "Less", "Greater" => "AtMost",
        "AtMost" => "Greater", "Same" => "Different", "Different" => "Same",
        _ => throw Refuse("unknown comparison")
    }, n.Args);

    // A guarded value may only escape via the matching arm of its select.
    // This includes the inverted guard generated by a continue statement.
    private static void CheckGuard(Rows rows, int id)
    {
        var a = rows[id];
        if (!a.Guards.IsEmpty && (a.Guards.Length != 1 || id == rows.Count ||
            !rows[Math.Abs(a.Guards[0])].Guards.IsEmpty)) throw Refuse("nested or escaping guard");
        for (int i = 0; i < a.Inputs.Length; i++)
        {
            var guards = rows[a.Inputs[i]].Guards;
            if (guards.IsEmpty || a.Guards.AsSpan().SequenceEqual(guards.AsSpan())) continue;
            if (!a.Guards.IsEmpty || a.Name != "Select" || i == 0 ||
                guards[0] != (i == 1 ? a.Inputs[0] : -a.Inputs[0])) throw Refuse("unmatched guard");
        }
    }

    private static bool SamePort(string op, Node column) =>
        op.EndsWith(column.Number == 8 ? ".ulong" : ".int", StringComparison.Ordinal);

    private static Node Empty(ByteConstant data)
    {
        if (data.Equals(new ByteConstant(OwnedColumn.Empty("ulong")))) return new("Empty", [], 8);
        if (data.Equals(new ByteConstant(OwnedColumn.Empty("int")))) return new("Empty", [], 4);
        throw Refuse("initial column");
    }

    private Node Loop(Node[] x, Plan step, Node[] pair)
    {
        var next = Expand(step, [new("State", []), new("Index", []), .. x.Skip(2)], true);
        // Normalize total += f(bytes[i]) to the same element proof as an
        // append followed by a sum. The previous state is only the addend.
        Node? seed = null;
        if (x[0].Op == "Length" && x[1].Op == "Const" &&
            next is { Op: "Add", Args: [{ Op: "State" }, _] } or { Op: "FilteredSum" })
        {
            seed = x[1];
            x = [x[0], new("Empty", [], 4)];
            next = next.Op == "Add" ? new("Append", [next.Args[1]], 4)
                : new("Append", [next.Args[0], next.Args[1]], 4);
        }
        if (next.Op == "Append" && x[1].Value.Op == "Empty" && x[1].Value.Number == next.Number)
        {
            var extent = x[0].Value;
            var sourceColumn = extent.Op == "Size" ? extent.Args[0] : null;
            var parent = sourceColumn?.Value;
            if (parent != null)
            {
                if (next.Number != 4 || parent.Number != 4) throw Refuse("incompatible column");
                parent.Readers++;
                parent.FeedsMap = true;
                if (x[0].Op == "Then" || x[1].Op == "Then" || sourceColumn!.Op == "Then")
                    parent.Ordered = true;
            }
            else if (extent.Op != (next.Number == 8 ? "Words" : "Length")) throw Refuse("iteration bound");
            var input = next.Number == 8 ? extent.Args[0].Args[0] : extent.Args[0];
            bool ValidInput(Node arg) => arg == input || pair.Contains(input) && pair.Contains(arg);
            // Only total element maps. A read at i (or 8*i) is covered by
            // the count. Every checked intermediate must fit before fusion.
            long Bound(Node term)
            {
                // Count expanded edges too. A small shared graph can otherwise
                // produce an exponentially large sequence of stack operations.
                if (--remaining < 0) throw Refuse("element expansion limit");
                return term switch
                {
                    { Op: "Item" } when parent != null && term.Args[0] == sourceColumn => (long)parent.Mask,
                    { Op: "Byte" } when parent == null && next.Number == 4 && ValidInput(term.Args[0]) => 255,
                    { Op: "Little" or "Big" } when next.Number == 8 && ValidInput(term.Args[0]) => 0,
                    { Op: "Const", Number: >= 0 } when next.Number == 4 => term.Number,
                    { Op: "Add" or "Mul", Args: [var l, var r] } when next.Number == 4 =>
                        Checked(term.Op, Bound(l), Bound(r)),
                    // Both operands in the int map are proven nonnegative.
                    // AND can only clear bits. Still visit both operands so a
                    // failing intermediate cannot hide behind a zero mask.
                    { Op: "BitAnd", Args: [var l, var r] } when next.Number == 4 =>
                        Math.Min(Bound(l), Bound(r)),
                    { Op: "BitAnd" or "BitOr" or "BitXor", Args: [var l, var r] } =>
                        BitBound(Bound(l), Bound(r)),
                    _ => throw Refuse("unproven map element")
                };
            }
            long max = Bound(next.Args[0]);
            if (next.Args.Length == 2)
                foreach (var operand in next.Args[1].Args) Bound(operand);
            var map = new Node("Map", [x[0], x[1], .. next.Args], next.Number, (ulong)max);
            Columns.Add(map);
            if (seed == null) return map;
            map.Direct = true;
            map.Readers++;
            if (max * map.Capacity + seed.Number > int.MaxValue)
                throw Refuse("direct sum may overflow");
            return new("Sum", [new("Size", [map]), seed, new("Item", [map])]);
        }
        if (x[0].Value is not { Op: "Size", Args: [var source] } ||
            x[1].Value.Op != "Const" ||
            next is not { Op: "Add", Args: [{ Op: "State" }, var contribution] })
            throw Refuse("expected a forward sum");
        var column = source.Value;
        var item = contribution switch
        {
            { Op: "Bits", Args: [var v] } when column.Number == 8 => v,
            { Op: "Item" } when column.Number == 4 => contribution,
            { Op: "Div", Args: [{ Op: "Const", Number: >= 0 }, var v] } when column.Number == 4 => v,
            _ => throw Refuse("unsupported reduction")
        };
        // The count must already demand the exact indexed value, including
        // any ordered work attached to that value.
        var indexed = source;
        if (item.Op != "Item") throw Refuse("expected a column read");
        while (indexed != item.Args[0] && indexed.Op == "Then") indexed = indexed.Args[^1];
        if (indexed != item.Args[0]) throw Refuse("different indexed column");
        column.Readers++;
        long largest = column.Number == 8 ? 64 : (long)column.Mask;
        long count = ColumnOperation.Capacity(column.Number == 8 ? "ulong" : "int");
        bool checkSum = contribution.Op == "Div" || x[1].Value.Number + largest * count > int.MaxValue;
        if (checkSum)
            column.Materialize = "potential reduction fault";
        if (x[0].Op == "Then" || x[1].Op == "Then" || source.Op == "Then" && column.Pipeline) column.Ordered = true;
        return new("Sum", [x[0], x[1], contribution]) { CheckSum = checkSum };
    }

    private static long Checked(string op, long x, long y)
    {
        long max = op == "Add" ? x + y : x * y;
        return max <= int.MaxValue ? max : throw Refuse("map arithmetic may overflow");
    }

    private static long BitBound(long x, long y) => (1L << (64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)(x | y)))) - 1;
}
