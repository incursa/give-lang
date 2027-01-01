// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;
using Rows = Monad.Library.ArrayLoops.Rows;

namespace Monad.Library;

// Expand a closed byte stream once. Its output recurrence selects either
// a histogram and pointwise map or a sequence of independent gathers.
// No function name, source coordinates or application constants participate.
internal sealed class ByteTransform
{
    internal sealed class Expr(string op, params Expr[] args)
    {
        internal readonly string Op = op;
        internal readonly Expr[] Args = args;
        internal int Value { get; init; }
    }

    internal const int Keys = 256;
    // Bound code generation and the number of dispatches under one join.
    // The native session checks the same bound before creating pipelines.
    internal const int MaxPasses = 8;
    internal readonly List<Expr> Scans = [];
    internal readonly Expr Map;
    internal readonly List<Stencil> Passes = [];
    private readonly Expr input = new("Input");
    private readonly Dictionary<string, Plan> functions;
    private readonly Expr pixel = new("Pixel"), bins = new("Bins"), length = new("Length");
    private int remaining = 8192;
    private bool histogram;
    internal sealed record Reduction(Expr Key, Expr Weight, int MaxWeight);
    internal Reduction? Regroup { get; private set; }
    internal bool IndexedLookup { get; private set; }

    internal static bool Candidate(EntryPackage p) =>
        p.Exports is [var entry] && p.Analyze(entry).Output == "bytes";

    private static InvalidDataException Unsupported(string detail) =>
        new($"GV3010: byte transform requires independent counts and a pointwise output ({detail}).");

    private readonly bool graph;

    internal ByteTransform(IEnumerable<Stencil> stages)
    {
        functions = [];
        Passes.AddRange(stages);
        Map = input;
    }

    internal static Expr ExpandGraph(EntryPackage package, EntrySummary entry)
    {
        var reader = new ByteTransform(package, true);
        Expr[] inputs = [.. Enumerable.Range(0, entry.Inputs.Length)
            .Select(i => new Expr("Input") { Value = i })];
        return reader.Expand(entry.Plan, inputs, false);
    }

    internal ByteTransform(EntryPackage package) : this(package, false)
    {
        if (package.Exports is not [var name] || package.Library != null || package.RecordResults.Count != 0)
            throw Unsupported("one closed entry");
        var entry = package.Analyze(name);
        if (entry.Inputs is not ["bytes"] || entry.Output != "bytes" || !entry.Requirements.IsEmpty)
            throw Unsupported("pure bytes to bytes");
        var result = Expand(entry.Plan, [input], false);
        if (result.Op == "Frame")
        {
            while (result.Op == "Frame")
            {
                if (Passes.Count == MaxPasses) throw Unsupported($"at most {MaxPasses} neighborhood passes");
                Passes.Add(Stencil.Prove(result.Args[0], result.Args[1]));
                result = result.Args[0];
            }
            if (result != input) throw Unsupported("expected a byte stream");
            Passes.Reverse();
            Map = result;
            return;
        }
        if (!histogram || result is not {Op:"Map", Args:[var map]})
            throw Unsupported("missing histogram or output");
        Map = map;
        // Bound generated expression size separately from graph size.
        int budget = 4096;
        void Check(Expr e, bool scalar, int depth)
        {
            if (--budget < 0 || depth > 128) throw Unsupported("expression budget");
            if (e.Op is "Const" or "Length" or "Saved") return;
            if (scalar && e.Op is "A" or "B" or "Index" or "Frequency") return;
            if (!scalar && e.Op is "Pixel" or "Popularity") return;
            if (!scalar && e is { Op:"Lookup", Args:[var address] })
            {
                CheckByteFunction(address, Keys-1);
                IndexedLookup = true;
                return;
            }
            if (e.Op is not ("Add" or "Sub" or "Mul" or "Div" or "BitAnd" or "BitOr" or "BitXor" or
                "Same" or "Different" or "Less" or "Greater" or "AtMost" or "AtLeast" or "Select"))
                throw Unsupported("nonlocal dependency " + e.Op);
            foreach (var a in e.Args) Check(a, scalar, depth+1);
        }
        Check(Map, false, 0);
        foreach (var scan in Scans)
            foreach (var e in scan.Args) Check(e, true, 0);
        ProveScans();
    }

    private ByteTransform(EntryPackage package, bool graph)
    {
        this.graph = graph;
        Map = input;
        functions = package.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        foreach (var plan in functions.Values)
        {
            if (plan.Roots is not [var root] || root != plan.Result || plan.Result != plan.Steps.Length)
                throw Unsupported("completion roots");
            foreach (var step in plan.Steps)
                if (step.Activity.Effect != Effect.Pure || step.Previous != null ||
                    !step.Predecessors.IsDefaultOrEmpty || !step.Activity.Groups.IsDefaultOrEmpty ||
                    !step.Activity.After.IsEmpty) throw Unsupported("ordered work");
        }
    }

    private Expr Expand(Plan plan, Expr[] arguments, bool body, bool gather = false)
    {
        if ((remaining -= plan.Steps.Length) < 0 || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw Unsupported("expansion budget");
        var rows = new Rows(plan);
        var slots = new Expr[rows.Count+1];
        for (int i = 1; i <= rows.Count; ++i)
        {
            var a = rows[i];
            // An input with an extra guard may escape only through that arm.
            if ((remaining -= a.Inputs.Length + a.Guards.Length) < 0 || a.Guards.Length > 32 ||
                i == rows.Count && !a.Guards.IsEmpty) throw Unsupported("guards or expansion budget");
            for (int j = 0; j < a.Inputs.Length; j++)
                foreach (int g in rows[a.Inputs[j]].Guards)
                    if (!a.Guards.Contains(g) && !(a.Name == "Select" && j > 0 &&
                        g == (j == 1 ? a.Inputs[0] : -a.Inputs[0]))) throw Unsupported("escaping guard");
            Expr[] x = [.. a.Inputs.Select(n => slots[n])];
            if (a.Form == Form.Argument) slots[i] = arguments[a.Literal!.Value];
            else if (a.Name.StartsWith("call.", StringComparison.Ordinal))
                slots[i] = Expand(functions[a.Name[5..]], x, body, gather);
            else if (!body && a.Name.StartsWith("Iterate.", StringComparison.Ordinal))
                slots[i] = Loop(functions[a.Name[8..]], x);
            else slots[i] = (a.Name,x) switch
            {
                ("Const",[]) when a.Type == "int" => new("Const") { Value = a.Literal!.Value },
                ("Bytes",[]) when a.Bytes != null && a.Bytes.Equals(new ByteConstant(OwnedColumn.Empty("int"))) => new("Empty"),
                ("Text",[]) when a.Text == "" => new("EmptyText"),
                ("Utf8",[{Op:"EmptyText"}]) => new("EmptyOutput"),
                ("Copy" or "Flag",[var v]) => v,
                ("Record",_) when graph && !body => new("Report",x),
                ("Record",[var v]) => new("Wrap",v),
                ("Field.0",[{Op:"Wrap",Args:[var v]}]) => v,
                ("BlockState",[_,_]) when a.Type == "locals.int.int" => new("Pair",x),
                ("BlockField.0" or "BlockField.1",[{Op:"Pair"} pair]) => pair.Args[a.Name[^1]-'0'],
                ("Truth",[{Op:"Const",Value:0}]) => new("False"),
                ("IterationResult" or "BlockResult",[{Op:"False"},var v]) => new("Next",v),
                ("ByteCount",[{Op:"Input" or "Concat"}]) when graph => new("Extent",x),
                ("ByteCount",[{Op:"Frame"}]) => new("Extent",x),
                ("Slice",[{Op:"Concat"} src,var at,{Op:"Const",Value:1}])
                    when graph && gather => new("Cell",src,at),
                ("Slice",[{Op:"Input" or "Frame"} src,var at,{Op:"Const",Value:1}])
                    when gather => new("Cell",src,at),
                ("ByteAt",[{Op:"Cell"} cell,{Op:"Const",Value:0}]) => new("Read",cell.Args),
                ("Mod",[_,_]) when gather && a.Type == "int" => new("Mod",x),
                ("ByteCount",[{Op:"Input"}]) => length,
                ("Slice",[{Op:"Input"},{Op:"Index"},{Op:"Const",Value:1}]) => new("Window"),
                ("ByteAt",[{Op:"Window"},{Op:"Const",Value:0}]) => pixel,
                ("Byte",[var v]) => new("Byte",v),
                ("ConcatBytes",[_,_]) => new("Concat",x),
                ("ColumnAppend.int",[_,_]) => new("Append",x),
                ("ColumnSet.int",[_,_,_]) => new("Set",x),
                ("ColumnGet.int",[{Op:"Bins"},{Op:"Index"}]) => new("Frequency"),
                ("ColumnGet.int",[{Op:"Bins"},{Op:"Pixel"}]) => new("Popularity"),
                ("ColumnGet.int",[{Op:"Bins"},var address]) => new("Lookup",address),
                ("ColumnGet.int",[_,_]) => new("Get",x),
                ("ColumnCount.int",[{Op:"Bins"}]) => new("BinCount"),
                ("Select",[_,_,_]) when a.Type=="int" => new("Select",x),
                ("Less" or "Greater" or "Same" or "Different" or "AtMost" or "AtLeast",[_,_])
                    when a.Type is "bool" or "int" => new(a.Name,x),
                ("Add" or "Sub" or "Mul" or "Div" or "BitAnd" or "BitOr" or "BitXor",[_,_])
                    when a.Type=="int" => new(a.Name,x),
                _ => throw Unsupported(a.Name)
            };
        }
        return slots[plan.Result];
    }

    private Expr Loop(Plan body, Expr[] args)
    {
        var state = new Expr("State");
        bool scan = args[0].Op=="BinCount" && args[1].Op=="Pair";
        if (scan) state = new("Pair",new Expr("A"),new Expr("B"));
        // Only retain tap addresses for a source-sized byte append loop.
        // No scan for application names or operations in other functions.
        var stream = args[0] == length ? input : args[0].Op == "Extent" ? args[0].Args[0] : null;
        bool gather = !histogram && stream != null && args[1].Op == "EmptyOutput";
        var step = Expand(body,[state,new("Index"),..args.Skip(2)],true,gather);
        if (step is not {Op:"Next",Args:[var next]}) throw Unsupported("early exit");
        if (args[0] is {Op:"Const",Value:Keys} && args[1].Op=="Empty" &&
            next is {Op:"Append",Args:[{Op:"State"},{Op:"Const",Value:0}]}) return new("Zeros");
        if (args[0]==length && args[1].Op=="Zeros" &&
            next is {Op:"Set",Args:[{Op:"State"},var key,{Op:"Add",Args:[var left,var right]}]})
        {
            if (right.Op=="Get") (left,right) = (right,left);
            if (left is not {Op:"Get",Args:[{Op:"State"},var prior]})
                throw Unsupported("not an additive update");
            // All bin references share a single logical table. Never conflate
            // two different reductions even when one is only used by a scan.
            if (key != pixel || prior != pixel || right is not {Op:"Const",Value:1})
            {
                if (histogram) throw Unsupported("multiple indexed reductions");
                var indices = CheckByteFunction(key, Keys-1);
                if (!indices.AsSpan().SequenceEqual(CheckByteFunction(prior, Keys-1)))
                    throw Unsupported("different read and write keys");
                var weights = CheckByteFunction(right, int.MaxValue / Monad.Runtime.Library.MaxUnits);
                Regroup = new(key,right,weights.Max());
            }
            else if (Regroup != null) throw Unsupported("multiple indexed reductions");
            histogram = true;
            return bins;
        }
        if (scan && next.Op=="Pair" && Scans.Count<8)
        {
            int slot = Scans.Count*2;
            Scans.Add(new("Scan",[..args[1].Args,..next.Args]));
            return new("Pair",new Expr("Saved"){Value=slot},new Expr("Saved"){Value=slot+1});
        }
        if (gather && stream != null &&
            next is {Op:"Concat",Args:[{Op:"State"},{Op:"Byte",Args:[var expr]}]})
            return new("Frame",stream,expr);
        if (args[0]==length && args[1].Op=="EmptyOutput" &&
            next is {Op:"Concat",Args:[{Op:"State"},{Op:"Byte",Args:[var value]}]}) return new("Map",value);
        throw Unsupported("unproved recurrence");
    }

    // Exhaust the byte domain before moving a computation across the fold.
    // Bound expanded trees as well as the graph, including shared subtrees.
    private int functionBudget = 512;
    private int[] CheckByteFunction(Expr expression, int maximum)
    {
        void Validate(Expr e, int depth)
        {
            if (--functionBudget < 0 || depth > 32) throw Unsupported("byte expression budget");
            if (e.Op is "Const" or "Pixel") return;
            if (e.Op is not ("Add" or "Sub" or "Mul" or "Div" or "BitAnd" or "BitOr" or "BitXor"))
                throw Unsupported("index or weight depends on other state");
            foreach (var child in e.Args) Validate(child,depth+1);
        }
        static int Evaluate(Expr e, int value)
        {
            if (e.Op=="Const") return e.Value;
            if (e.Op=="Pixel") return value;
            int a = Evaluate(e.Args[0],value), b = Evaluate(e.Args[1],value);
            return e.Op switch
            {
                "Add"=>checked(a+b), "Sub"=>checked(a-b), "Mul"=>checked(a*b), "Div"=>a/b,
                "BitAnd"=>a&b, "BitOr"=>a|b, "BitXor"=>a^b,
                _=>throw Unsupported("byte expression")
            };
        }
        Validate(expression,0);
        var results = new int[Keys];
        for (int i=0; i<Keys; ++i)
        {
            try { results[i] = Evaluate(expression,i); }
            catch (ArithmeticException) { throw Unsupported("fallible index or weight"); }
            if ((uint)results[i] > (uint)maximum) throw Unsupported("unbounded index or weight");
        }
        return results;
    }

    // Invariants moved before the map must be total even if a byte never
    // requests them. Propagate inclusive ranges through all 256 scan steps.
    private void ProveScans()
    {
        const long max = Monad.Runtime.Library.MaxUnits;
        var saved = new List<(long,long)>();
        (long,long) a = default, b = default;
        int i = 0;
        (long,long) Bound(Expr e)
        {
            switch (e.Op)
            {
                case "Length": return (0,max);
                case "Frequency": return (0,max*(Regroup?.MaxWeight ?? 1));
                case "Const": return (e.Value,e.Value);
                case "Index": return (i,i);
                case "A": return a;
                case "B": return b;
                case "Saved": return saved[e.Value];
            }
            var (l,h) = Bound(e.Args[0]);
            var (x,y) = Bound(e.Args[1]);
            if (e.Op=="Select")
            {
                var (u,v)=Bound(e.Args[2]);
                return (Math.Min(x,u),Math.Max(y,v));
            }
            var (lo,hi) = e.Op switch
            {
                "Add" => (l+x,h+y), "Sub" => (l-y,h-x),
                "Div" when x==y && x>0 => (l/x,h/x),
                "Mul" when l>=0 && x>=0 => (l*x,h*y),
                "Less" or "Greater" or "AtMost" or "AtLeast" or "Same" or "Different" => (0L,1L),
                _ => throw Unsupported("unproven scan arithmetic")
            };
            if (lo<int.MinValue || hi>int.MaxValue) throw Unsupported("possible scan overflow");
            return (lo,hi);
        }
        foreach (var scan in Scans)
        {
            (a,b)=(Bound(scan.Args[0]),Bound(scan.Args[1]));
            for (i=0;i<Keys;i++) (a,b)=(Bound(scan.Args[2]),Bound(scan.Args[3]));
            saved.Add(a); saved.Add(b);
        }
    }
}
