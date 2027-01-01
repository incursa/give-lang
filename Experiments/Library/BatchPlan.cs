// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;
using Rows = Monad.Library.ArrayLoops.Rows;

namespace Monad.Library;

// Narrow the verified call graph to private page producers and an ordered
// scalar consumer. A page is independently schedulable only when both loops
// close over that page alone. Neither helper names nor input values are hints.
internal sealed class BatchPlan
{
    internal readonly Plan Main;
    internal readonly Dictionary<string, Plan> Functions;
    internal readonly int Arity;
    internal readonly int Stride;
    internal readonly Plan Decoder;
    internal readonly Plan Combine;
    internal readonly List<Fragment> Fragments = [];
    internal readonly Dictionary<int, int> Encoded = [], Decoded = [];
    internal readonly HashSet<int> Reductions = [];
    internal readonly int Item, Cursor, SizeResult;
    internal enum Part { Tag, Little, Big, Number, Slice }
    internal readonly record struct Fragment(Part Kind, int Offset, int SizeOffset = 0, int Max = 0);
    internal int Capacity => Fragments.Sum(f => f.Kind switch
    {
        Part.Tag => 1, Part.Number => 2, Part.Slice => f.Max, _ => 10
    });
    internal readonly bool Split;
    internal bool SeedUsesSize { get; private set; }
    internal int SeedSlot { get; private set; }
    internal readonly bool StreamFold;

    // Fusing the consumer with the producer moves arithmetic before later
    // row checks. Require a total combiner so an eager fault cannot win.
    // Each entry is an unsigned upper bound, never a sample or a guess.
    private static bool TotalFold(Plan body)
    {
        var bound = new ulong[body.Steps.Length + 1];
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            if (a.Name == "Const" && a.Literal is int n)
            {
                bound[a.Id] = unchecked((ulong)n);
                continue;
            }
            if (a.Type != "ulong") return false;
            if (a.Form == Form.Argument) { bound[a.Id] = ulong.MaxValue; continue; }
            if (a.Inputs is not [var x, var y]) return false;
            ulong l = bound[x], r = bound[y];
            switch (a.Name)
            {
                case "ConstU64" when body.Steps[x-1].Activity.Name == "Const" &&
                    body.Steps[y-1].Activity.Name == "Const":
                    bound[a.Id] = (l << 32) | (uint)r; break;
                case "Add" when l <= ulong.MaxValue - r: bound[a.Id] = l + r; break;
                case "Mul" when r == 0 || l <= ulong.MaxValue / r: bound[a.Id] = l * r; break;
                case "BitAnd": bound[a.Id] = Math.Min(l,r); break;
                case "BitOr": case "BitXor": bound[a.Id] = ulong.MaxValue; break;
                case "Ushr" when body.Steps[y-1].Activity.Name == "Const" && r < 64:
                    bound[a.Id] = l >> (int)r; break;
                case "Shl" when body.Steps[y-1].Activity.Name == "Const" && r < 64:
                    bound[a.Id] = ulong.MaxValue; break;
                default: return false;
            }
        }
        return true;
    }
    // The wide batch ABI is opt-in by deployment. A partition still fits
    // the ordinary byte and iteration ceilings, including its value column.
    internal const int MaxPartitions = 32;
    internal int PartitionRows => Math.Min(MaxRows, Monad.Runtime.Library.MaxUnits / Stride);
    internal int InputRows => Split ? Math.Min(PartitionRows * MaxPartitions,
        16 * Monad.Runtime.Library.MaxUnits / Math.Max(Math.Max(Stride, Capacity), sizeof(ulong))) : MaxRows;
    internal int Grain => Math.Min(PartitionRows, Math.Max(1, (512 * 1024) / Stride));
    internal int MaxRows => Math.Min(ScalarPlan.MaxIterations, Monad.Runtime.Library.MaxUnits / Capacity);
    internal static InvalidDataException Unsupported(string detail) =>
        new($"GV3010: expected pure independent byte pages with a checked ordered reduction ({detail}).");
    private static void Need(bool ok, string reason)
    {
        if (!ok) throw Unsupported(reason);
    }

    internal Plan Target(Activity a, string prefix = "call.")
    {
        if (!a.Name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Functions.TryGetValue(a.Name[prefix.Length..], out var p)) throw Unsupported(a.Name);
        return p;
    }

    internal BatchPlan(EntryPackage package)
    {
        if (package.Exports is not [var name] || package.Library != null || package.RecordResults.Count != 0)
            throw Unsupported("one entry");
        var entry = package.Analyze(name);
        Main = entry.Plan;
        Arity = entry.Inputs.Length;
        Need(Arity is >= 1 and <= 32 && entry.Inputs.All(t => t == "bytes") &&
            entry.Output == "ulong" && entry.Requirements.Length == 0, "signature");
        Functions = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        foreach (var p in Functions.Values)
        {
            Need(p.Result == p.Steps.Length && p.Roots is [var root] && root == p.Result &&
                p.Steps.Length <= 512, "extra roots or oversized body");
            foreach (var s in p.Steps)
                Need(s.Activity.Effect == Effect.Pure && s.Previous == null && s.Predecessors.IsDefaultOrEmpty &&
                    s.Activity.Groups.IsDefaultOrEmpty, "resource or effect");
        }

        var m = new Rows(Main);
        if (Arity == 1 && Main.Steps.Any(s => s.Activity.Name.StartsWith("Iterate.", StringComparison.Ordinal)))
        {
            Split = true;
            (Stride, Decoder, Combine, SizeResult) = Partition(m);
            StreamFold = TotalFold(Combine);
            Item = Decoder.Result;
            Cursor = 0;
            return;
        }

        Plan? encode = null, read = null, reduce = null, combine = null;
        foreach (var s in Main.Steps)
        {
            var a = s.Activity;
            Need(a.Guards.IsEmpty && a.After.IsEmpty && a.Name is not ("Select" or "Require"), "guard or serial dependency");
            if (!a.Name.StartsWith("call.", StringComparison.Ordinal)) continue;
            var fn = Target(a);
            if (a.Type == "bytes" && a.Inputs is [var page] && m[page].Form == Form.Argument)
            {
                Need((encode ??= fn) == fn, "mixed producers");
                Encoded.Add(a.Id, m[page].Literal!.Value);
            }
            else if (a.Inputs is [var wire, var count] && Encoded.TryGetValue(wire, out int index))
            {
                Need((read ??= fn) == fn, "mixed readers");
                if (m[count] is not { Name: "Div", Inputs: [var length, var width] } ||
                    m[width] is not { Name: "Const", Literal: > 0 } ||
                    !m.Is(length, "ByteCount", [m[wire].Inputs[0]])) throw Unsupported("dependent size");
                int stride = m[width].Literal!.Value;
                Need(Stride == 0 || Stride == stride, "different row widths");
                Stride = stride;
                Decoded.Add(a.Id, index);
            }
            else if (a.Inputs is [_, var list] && Decoded.ContainsKey(list))
            {
                Need((reduce ??= fn) == fn, "different reductions");
                Reductions.Add(a.Id);
            }
            else Need(a.Inputs.Length == 2 && a.Inputs.All(i => m[i].Type == "ulong") &&
                a.Type == "ulong" && (combine ??= fn) == fn, "scalar combiner");
        }
        Need(Encoded.Count == Arity && Encoded.Values.Distinct().Count() == Arity &&
            Decoded.Count == Arity && Decoded.Values.Distinct().Count() == Arity &&
            Reductions.Count > 0 && Stride <= Monad.Runtime.Library.MaxUnits, "page coverage");
        Combine = combine ?? throw Unsupported("scalar combine");
        // Launch only pages known to be unconditional work. In particular
        // a final call which ignores its accumulator could otherwise erase
        // earlier reads. Guarded reductions need a different scheduler.
        var live = Reachable(Main);
        Need(Decoded.Keys.All(live.Contains) && Reductions.All(live.Contains) &&
            Encoded.Keys.All(live.Contains), "unused page");
        Need(Combine.Steps.All(s => s.Activity.After.IsEmpty && s.Activity.Guards.IsEmpty &&
            s.Activity.Name is not ("Select" or "Require")) && Reachable(Combine).IsSupersetOf([1,2]),
            "conditional or unused combine operand");
        CheckWriter(new Rows(encode!));
        Need(CheckReduction(new Rows(reduce!)) == Combine, "different combiner");
        (Decoder, Item, Cursor) = CheckReader(new Rows(read!));
    }

    private static HashSet<int> Reachable(Plan p)
    {
        var live = new HashSet<int> { p.Result };
        for (int i = p.Result; i > 0; i--)
            if (live.Contains(i)) live.UnionWith(p.Steps[i-1].Activity.Inputs);
        return live;
    }

    // Prove a map with two loop-carried outputs. The only reads of
    // previous state are addition of the encoded width and tail append.
    // A private record decoder can neither consume its neighbour nor
    // depend on the running byte count. The reduction remains ordered.
    private (int, Plan, Plan, int) Partition(Rows m)
    {
        if (m.Count < 21 || m[3] is not {Literal: int stride} || stride <= 0 ||
            stride > Monad.Runtime.Library.MaxUnits) throw Unsupported("row stride");
        Need(m.Is(2,"ByteCount",[1]) && m.Is(3,"Const",[],stride) && m.Is(4,"Mod",[2,3]) &&
            m.Is(5,"Const",[],0) && m.Is(6,"Same",[4,5]) && m.Is(7,"Flag",[6]) &&
            m.Is(8,"Require",[7,7]) &&
            Main.Steps.Skip(8).All(s => s.Activity.After is [8] && s.Activity.Guards.IsEmpty),
            "unaligned or conditional input");

        // Discover state by use, allowing either declaration order.
        var loops = Main.Steps.Select(s => s.Activity)
            .Where(a => a.Name.StartsWith("Iterate.", StringComparison.Ordinal)).ToArray();
        if (loops is not [var loop] || loop.Inputs is not [var extent,var initial,1] ||
            m[extent] is not {Name:"Div", Inputs:[var count,var divisor]} ||
            !m.Is(count,"ByteCount",[1],after:8) || !m.Is(divisor,"Const",[],stride,after:8) ||
            m[initial] is not {Name:"BlockState", Inputs:[var a,var b]})
            throw Unsupported("batch extent");
        bool sizeFirst = m[a].Name == "Const";
        int values = sizeFirst ? b : a;
        if (!m.Is(sizeFirst ? a : b,"Const",[],0,after:8) ||
            m[values] is not {Name:"Field.0", Inputs:[var array]} ||
            m[array] is not {Name:"Record", Inputs:[var seed]} ||
            m[seed] is not {Name:"Bytes", Bytes:{ } empty} ||
            !empty.Equals(new ByteConstant(OwnedColumn.Empty("ulong"))))
            throw Unsupported("initial size and column");
        string sizeField = sizeFirst ? "BlockField.0" : "BlockField.1";
        string arrayField = sizeFirst ? "BlockField.1" : "BlockField.0";
        var step = Target(loop, "Iterate.");
        var q = new Rows(step);
        if (step.Steps.Any(s => !s.Activity.After.IsEmpty || !s.Activity.Guards.IsEmpty) ||
            q[q.Count] is not { Name: "BlockResult", Inputs: [var stop, var state] } ||
            q[stop] is not { Name: "Truth", Inputs: [var zero] } || !q.Is(zero,"Const",[],0) ||
            q[state] is not { Name: "BlockState", Inputs: [var x,var y] } ||
            q[sizeFirst ? x : y] is not { Name: "Add", Inputs: [var l,var r] })
            throw Unsupported("dependent iteration or early exit");
        bool priorFirst = q[l].Name == sizeField;
        if (!q.Is(priorFirst ? l : r,sizeField,[1]) ||
            q[priorFirst ? r : l] is not { Name: "ByteCount", Inputs: [var wire] } ||
            q[wire].Inputs is not [3,var offset] || q[offset] is not {Name:"Mul", Inputs:[2,var width]} ||
            !q.Is(width,"Const",[],stride) ||
            q[sizeFirst ? y : x] is not { Name: "Field.0", Inputs: [var product] } ||
            q[product] is not { Name: "Record", Inputs: [var append] } ||
            q[append] is not { Name: "ColumnAppend.ulong", Inputs: [var prior, var item] } ||
            q[prior] is not { Name:"Field.0", Inputs:[var record] } ||
            q[record] is not { Name:"Record", Inputs:[var old] } || !q.Is(old,arrayField,[1]) ||
            q[item].Inputs is not [var bytes] || bytes != wire)
            throw Unsupported("dependent size, offset or column");
        // Count and decode are the entire live use set for the bytes.
        // Both are synchronous and return scalars. Their common last use
        // dominates the next iteration, so one private record suffices.
        var used = Reachable(step);
        Need(step.Steps.Select(s => s.Activity).Where(op => used.Contains(op.Id) &&
            op.Inputs.Contains(wire)).All(op => op.Id == item || op.Name == "ByteCount"),
            "escaping record");
        var producer = Target(q[wire]);
        var decoder = Target(q[item]);
        Need(producer.Steps.All(s => s.Activity.Guards.IsEmpty && s.Activity.After.IsEmpty) &&
            decoder.Steps.All(s => s.Activity.After.IsEmpty) &&
            decoder.Steps[decoder.Result-1].Activity.Type == "ulong", "record boundary");
        CheckFragments(new Rows(producer), producer.Result, 1, stride);

        // Follow the reduction back to the same completed map. Only
        // constants and the checked size may feed its initial state.
        var live = Reachable(Main);
        var tail = Main.Steps.Skip(loop.Id).Select(s => s.Activity).Where(a => live.Contains(a.Id)).ToArray();
        var sizes = tail.Where(a => a.Name == sizeField && a.Inputs is [var id] && id == loop.Id).ToArray();
        var folds = tail.Where(a => a.Name.StartsWith("call.", StringComparison.Ordinal) &&
            a.Inputs is [_,var list] && m[list].Name == "Record").ToArray();
        if (sizes is not [var size] || folds is not [var fold] ||
            m[fold.Inputs[1]].Inputs is not [var field] || !m.Is(field,arrayField,[loop.Id],after:8))
            throw Unsupported("size and ordered fold");
        var combine = CheckReduction(new Rows(Target(fold)));
        bool Seed(int id) => m[id] is { Name:"Const", Type:"ulong" } ||
            m[id] is { Name:"ConstU64", Inputs:[var hi,var lo] } &&
            m[hi].Name == "Const" && m[lo].Name == "Const";
        bool Size(int id) => m.Is(id,"CastChecked",[size.Id],after:8) && m[id].Type == "ulong";
        int start = fold.Inputs[0];
        SeedSlot = start;
        SeedUsesSize = !Seed(start);
        Need(!SeedUsesSize || (m[start].Inputs is [var init, var total] && Seed(init) && Size(total) &&
            Target(m[start]) == combine), "reduction seed");
        // Walk back from the scalar result. An independent expression
        // such as a failing checked addition before the fold would change
        // fault precedence. Only literal and size operands may bypass it.
        var final = new HashSet<int> { fold.Id };
        foreach (var op in tail.Where(a => a.Id > fold.Id))
        {
            if (op.Name.StartsWith("call.", StringComparison.Ordinal))
                Need(Target(op) == combine, "foreign finalizer");
            if (op.Name is "Select" or "Require") throw Unsupported("conditional fold");
            if (op.Inputs.Any(final.Contains) && op.Inputs.All(id =>
                final.Contains(id) || id == size.Id || Size(id) || Seed(id) || m[id].Name == "Const"))
                final.Add(op.Id);
        }
        Need(final.Contains(Main.Result), "independent finalizer demand");
        Need(combine.Steps.All(s => s.Activity.After.IsEmpty &&
            s.Activity.Guards.IsEmpty && s.Activity.Name is not ("Select" or "Require")) &&
            Reachable(combine).IsSupersetOf([1,2]), "conditional or unused combine operand");
        Reductions.Add(fold.Id);
        return (stride, decoder, combine, size.Id);
    }

    private Plan CheckReduction(Rows p)
    {
        Need(p.Count == 6 && p.Is(3, "Field.0", [2]) && p.Is(4, "ColumnCount.ulong", [3]) &&
            p.Is(5, "Field.0", [2]) && p.Is(6, p[6].Name, [4,1,5]), "ordered reduction");
        var s = new Rows(Target(p[6], "Iterate."));
        Need(s.Count == 9 && s.Is(4, "Const", [], 0) && s.Is(5, "Truth", [4]) &&
            s.Is(6, "Copy", [3]) && s.Is(7, "ColumnGet.ulong", [6,2]) &&
            s.Is(8, s[8].Name, [1,7]) &&
            s.Is(9, "IterationResult", [5,8]), "loop-carried state");
        return Target(s[8]);
    }

    private void CheckWriter(Rows p)
    {
        Need(p.Count == 15 && p.Is(2,"ByteCount",[1]) && p.Is(3,"Const",[],Stride) &&
            p.Is(4,"Mod",[2,3]) && p.Is(5,"Const",[],0) && p.Is(6,"Same",[4,5]) &&
            p.Is(7,"Flag",[6]) && p.Is(8,"Require",[7,7]) && p.Is(9,"Text",[],after:8) &&
            p[9].Text == "" && p.Is(10,"Utf8",[9],after:8) && p.Is(11,"ByteCount",[1],after:8) &&
            p.Is(12,"Const",[],Stride,after:8) && p.Is(13,"Div",[11,12],after:8) &&
            p.Is(14,p[14].Name,[13,10,1],after:8) && p.Is(15,"Copy",[14],after:8), "row extent");
        var step = Target(p[14], "Iterate.");
        var q = new Rows(step);
        if (step.Steps.Any(s => !s.Activity.After.IsEmpty || !s.Activity.Guards.IsEmpty) ||
            q[q.Count] is not { Name: "BlockResult", Inputs: [var exit, var next] } ||
            q[exit] is not { Name: "Truth", Inputs: [var zero] } || !q.Is(zero,"Const",[],0) ||
            q[next] is not { Name: "ConcatBytes", Inputs: [1, var row] })
            throw Unsupported("nonlinear writer");

        CheckFragments(q, row, 3, Stride);
    }

    // Match a private record producer against one row. A separately
    // bound producer receives the checked row base as its second argument.
    private void CheckFragments(Rows q, int row, int source, int stride)
    {
        int Offset(int id, int size)
        {
            int delta = 0;
            if (q[id] is { Name: "Add", Inputs: [var start, var plus] })
            {
                if (q[plus] is not { Name: "Const", Literal: >= 0 }) throw Unsupported("row offset");
                delta = q[plus].Literal!.Value;
                id = start;
            }
            bool atBase = Split ? id == 2 :
                q[id] is { Name: "Mul", Inputs: [2, var width] } && q.Is(width,"Const",[],stride);
            if (!atBase || delta > stride - size) throw Unsupported("cross-row access");
            return delta;
        }
        int Octet(int id)
        {
            if (q[id] is not { Name: "ByteAt", Inputs: [var view, var z] } || !q.Is(z,"Const",[],0) ||
                q[view] is not { Name: "Slice", Inputs: [var data,var pos,var one] } || data != source || !q.Is(one,"Const",[],1))
                throw Unsupported("byte source");
            return Offset(pos, 1);
        }
        void Append(int id)
        {
            if (Fragments.Count >= 64) throw Unsupported("row expansion");
            var a = q[id];
            if (a is { Name: "ConcatBytes", Inputs: [var left, var right] })
            {
                Append(left);
                Append(right);
            }
            else if (a is { Name: "Byte", Inputs: [var b] }) Fragments.Add(new(Part.Tag, Octet(b)));
            else if (a is { Name: "Retain", Inputs: [var view] } &&
                q[view] is { Name: "Slice", Inputs: [var src,var pos,var size] } && src == source &&
                q[size] is { Name: "Require", Inputs: [var guard,var len] } &&
                q[guard] is { Name: "Flag", Inputs: [var test] } &&
                q[test] is { Name: "AtMost", Inputs: [var x,var cap] } && x == len &&
                q[cap] is { Name: "Const", Literal: >= 0 and <= 255 })
            {
                int max = q[cap].Literal!.Value;
                Fragments.Add(new(Part.Slice, Offset(pos,max), Octet(len), max));
            }
            else if (a.Inputs is [var value] && CanonicalWriter(new Rows(Target(a))))
            {
                if (q[value] is { Name: "CastChecked", Type: "ulong", Inputs: [var n] })
                    Fragments.Add(new(Part.Number, Octet(n)));
                else if (q[value].Inputs is [var bytes,var address] && bytes == source &&
                    ArrayLoops.WordReader(Functions, new Rows(Target(q[value])), out bool big))
                    Fragments.Add(new(big ? Part.Big : Part.Little, Offset(address,8)));
                else throw Unsupported("word source");
            }
            else throw Unsupported("encoded fragment");
        }
        Append(row);
        Need(Capacity > 0, "empty row");
    }

    private bool CanonicalWriter(Rows p) =>
        p.Count == 7 && p.Is(2,"Text",[]) && p[2].Text == "" && p.Is(3,"Utf8",[2]) &&
        p.Is(4,"Const",[],10) && p.Is(5,"BlockState",[1,3]) && p.Is(6,p[6].Name,[4,5]) &&
        p.Is(7,"BlockField.1",[6]) && VarIntLowering.EncodeLoop(Target(p[6], "Iterate."));

    private (Plan, int, int) CheckReader(Rows p)
    {
        Need(p.Count == 16 && p.Is(3,"Bytes",[]) && p[3].Bytes is { } empty &&
            empty.Equals(new ByteConstant(OwnedColumn.Empty("ulong"))) &&
            p.Is(4,"Record",[3]) && p.Is(5,"Const",[],0) && p.Is(6,"Field.0",[4]) &&
            p.Is(7,"BlockState",[6,5]) && p.Is(8,p[8].Name,[2,7,1]) && p.Is(9,"BlockField.0",[8]) &&
            p.Is(10,"Record",[9]) && p.Is(11,"BlockField.1",[8]) && p.Is(12,"ByteCount",[1]) &&
            p.Is(13,"Same",[11,12]) && p.Is(14,"Flag",[13]) && p.Is(15,"Require",[14,14]) &&
            p.Is(16,"Copy",[10],after:15), "consumed length");
        var body = Target(p[8], "Iterate.");
        var q = new Rows(body);
        if (body.Steps.Any(s => !s.Activity.After.IsEmpty) ||
            q[q.Count] is not { Name: "BlockResult", Inputs: [var exit,var state] } ||
            q[exit] is not { Name:"Truth", Inputs:[var z] } || !q.Is(z,"Const",[],0) ||
            q[state] is not { Name:"BlockState", Inputs:[var col,var cursor] } ||
            q[col] is not { Name:"Field.0", Inputs:[var product] } ||
            q[product] is not { Name:"Record", Inputs:[var append] } ||
            q[append] is not { Name:"ColumnAppend.ulong", Inputs:[var input,var item] } ||
            !q[q.Count].Guards.IsEmpty || !q[state].Guards.IsEmpty || !q[col].Guards.IsEmpty ||
            !q[product].Guards.IsEmpty || !q[append].Guards.IsEmpty || !q[exit].Guards.IsEmpty ||
            !q.Is(input,"Field.0",[5]) || !q.Is(5,"Record",[4]) || !q.Is(4,"BlockField.0",[1]) ||
            !q.Is(6,"BlockField.1",[1]))
            throw Unsupported("append and cursor");
        return (body, item, cursor);
    }

    internal void CheckWord(Plan fn)
    {
        var r = new Rows(fn);
        Need(r.Count == 5 && r.Is(3,"Const",[],10) && r.Is(4,"Const",[],1) &&
            r.Is(5,r[5].Name,[1,2,3,4]), "word width");
        var p = new Rows(Target(r[5]));
        Need(p.Count == 27 && p.Is(5,"Const",[],0) && p.Is(6,"AtLeast",[2,5]) &&
            p.Is(7,"Flag",[6]) && p.Is(8,"ByteCount",[1],guard:7) &&
            p.Is(9,"Less",[2,8],guard:7) && p.Is(10,"Truth",[9],guard:7) &&
            p.Is(11,"Select",[7,10,6]) && p.Is(12,"Flag",[11]) && p.Is(13,"Require",[12,12]) &&
            p.Is(14,"Const",[],0,after:13) && p.Is(15,"Const",[],0,after:13) && p.Is(16,"Truth",[15],after:13) &&
            p.Is(17,"BlockState",[14,2,16],after:13) && p.Is(18,p[18].Name,[3,17,1,3,4],after:13) &&
            p.Is(19,"BlockField.0",[18],after:13) && p.Is(20,"BlockField.1",[18],after:13) &&
            p.Is(21,"BlockField.2",[18],after:13) && p.Is(22,"Flag",[21],after:13) &&
            p.Is(23,"Require",[22,19],after:13) && p.Is(24,"Flag",[21],after:13) &&
            p.Is(25,"Require",[24,20],after:13) && p.Is(26,"Record",[23,25],after:13) &&
            p.Is(27,"Copy",[26],after:13) && VarIntLowering.DecodeLoop(Target(p[18],"Iterate.")), "word validation");
    }
}
