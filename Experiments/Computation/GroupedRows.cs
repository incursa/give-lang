// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation.Frozen;

namespace Monad.Computation;

/// <summary>Facts derived from a complete pure fold. The bound applies even
/// if every row selects the same key unless an explicit per-key limit
/// requires a full count of destinations. Each field reads only its own prior
/// value at that key and combines it with a total expression of one row.
/// No worker count, CPU features or device choices enter the proof.</summary>
public sealed partial class GroupedRows
{
    public sealed class Term
    {
        internal Term(int id, string op, int number, Term[] args) =>
            (Id, Op, Number, Args) = (id, op, number, [.. args]);
        public int Id { get; }
        public string Op { get; }
        public int Number { get; }
        public ImmutableArray<Term> Args { get; }
    }

    public sealed record Field(string Operation, Term Value, int Maximum, int ContributionMaximum)
    {
        public int Minimum { get; internal init; }
        public int ContributionMinimum { get; internal init; }
    }
    public ImmutableList<Field> Fields { get; }
    public ImmutableList<Term> Output { get; }
    public bool Packed { get; }
    public int Groups { get; }
    public int Stride { get; }
    public Term Key { get; }
    public int MaximumKey { get; }
    public int MaximumRows { get; }
    /// <summary>Maximum rows allowed at a single destination. If this is
    /// smaller than MaximumRows, checking field ranges alone is insufficient.</summary>
    public int MaximumRowsPerKey { get; }
    public RecordLayout? Input { get; }
    public RecordLayout? Result { get; }
    /// <summary>Reachable input expressions in dependency order. A load
    /// indexes a typed field or a byte offset within the verified stride.</summary>
    public ImmutableArray<Term> Expressions { get; }
    public ImmutableArray<int> Reads { get; }

    /// <summary>Check a complete, private result before making any row visible.
    /// This catches uninitialized buffers and impossible totals. A comparison
    /// run additionally checks every field against the CPU result.</summary>
    public void ValidateResult(ReadOnlySpan<int> cells, int rowCount)
    {
        if (rowCount < 0 || rowCount > MaximumRows || cells.Length != Groups * Fields.Count)
            throw new InvalidDataException("Grouped result has the wrong extent.");
        for (int i = 0; i < Fields.Count; i++)
        {
            var field = Fields[i];
            int width = Math.Min(MaximumRowsPerKey, rowCount);
            int lower = field.Operation == "sum" ? checked(field.ContributionMinimum * width) :
                field.Operation == "max" || width == 0 ? 0 : field.ContributionMinimum;
            int upper = field.Operation == "sum" ? checked(field.ContributionMaximum * width) :
                field.Operation == "min" || width == 0 ? 0 : field.ContributionMaximum;
            long total = 0;
            for (int key = 0; key < Groups; key++)
            {
                int value = cells[key * Fields.Count + i];
                if (value < lower || value > upper || key > MaximumKey && value != 0)
                    throw new InvalidDataException("Grouped result exceeds its proved bounds.");
                total += value;
            }
            // Different destinations can each hold a valid signed total
            // even when their combined value would not fit in one cell.
            long overall = (long)field.ContributionMaximum * rowCount;
            if (field.Operation == "sum" && (total < (long)field.ContributionMinimum * rowCount || total > overall ||
                field.Value.Op == "Const" && total != overall))
                throw new InvalidDataException("Grouped result has an inconsistent total.");
        }
    }

    private GroupedRows(Builder proof)
    {
        Fields = [.. proof.Fields];
        Output = [.. proof.Output];
        Packed = proof.Packed;
        Groups = proof.Groups;
        Stride = proof.Stride;
        Key = proof.Key;
        MaximumKey = proof.MaximumKey;
        MaximumRows = MaximumRowsPerKey = proof.MaximumRows;
        Input = proof.Input;
        Result = proof.Result;
        (Expressions, Reads) = Reachable(Key, Fields.Select(f => f.Value));
    }

    private static (ImmutableArray<Term>, ImmutableArray<int>) Reachable(Term key, IEnumerable<Term> values)
    {
        var expressions = ImmutableArray.CreateBuilder<Term>();
        var seen = new HashSet<Term>();
        void Include(Term t)
        {
            if (!seen.Add(t)) return;
            foreach (var argument in t.Args) Include(argument);
            expressions.Add(t);
        }
        Include(key);
        foreach (var field in values) Include(field);
        return (expressions.ToImmutable(), [.. expressions.Where(t => t.Op == "Load").Select(t => t.Number).Order()]);
    }

    // The byte route proves its own framing and output layout. Typed
    // record identity only comes from the separate bound component route.
    public GroupedRows(EntryPackage package) : this(new Builder(package)) { }

    public static bool Candidate(EntryPackage pkg) =>
        pkg.Exports.Length == 1 && pkg.Definitions.Any(d => d.Plan.Steps.Any(s => s.Activity.Name=="CountReplace")) &&
        pkg.Analyze(pkg.Exports.Single()).Plan.Steps.Any(s => s.Activity.Name=="BlockState");

    private sealed partial class Builder
    {
        internal readonly List<Field> Fields = [];
        internal readonly List<(string Operation, Term Value)> Merges = [];
        internal readonly HashSet<int> RequiredBounds = [];
        internal readonly List<Term> Output = [];
        internal bool Packed;
        internal int Groups, Stride, MaximumRows, MaximumKey;
        internal Term Key = null!;
        internal RecordLayout? Input, Result;
        private bool Typed => Input != null;
        private readonly Dictionary<string,Plan> functions;
        private readonly Dictionary<string, RecordLayout> layouts = new(StringComparer.Ordinal);
        private readonly Dictionary<(string,int,string),Term> terms = [];
        private readonly List<Term> obligations = [];
        private readonly HashSet<Term> proved = [];
        private readonly Term input, length, zero;
        private Term Index => Node("Index", loops);
        private Term Size => Node("Size", loops);
        private int budget = 8192, loops;

        private static InvalidDataException Reject(string reason) =>
            new($"GV3010: cannot prove a private grouped record reduction ({reason}).");

        private Term Node(string op, int number, params Term[] args)
        {
            var key = (op,number,string.Join(",",args.Select(t=>t.Id)));
            if (!terms.TryGetValue(key,out var term))
                terms.Add(key,term=new(terms.Count,op,number,args));
            return term;
        }
        private Term N(string op, params Term[] args) => Node(op,0,args);
        private Term C(int n) => Node("Const",n);

        internal Builder(EntryPackage package)
        {
            if (package.Exports is not [var name] || package.Library != null || package.RecordResults.Count != 0 ||
                package.Analyze(name) is not { Inputs:["bytes"], Output:"bytes", Requirements.IsEmpty:true } entry)
                throw Reject("one closed bytes entry");
            functions = package.Definitions.ToDictionary(d=>d.Name,d=>d.Plan,StringComparer.Ordinal);
            input=N("Input"); length=N("Length"); zero=C(0);
            var result=Expand(entry.Plan,[input],0);
            if (loops!=3 || result!=N("Output") || obligations.Any(t=>!proved.Contains(t)))
                throw Reject("unproved completion dependency");
        }

        internal Builder(EntrySummary entry, RecordLayout argument, RecordLayout result)
        {
            if (entry.Inputs.Length!=1 || !entry.Requirements.IsEmpty ||
                argument.Leaves.Length is <1 or >32 || argument.Leaves.Any(p=>p!="int") ||
                result.Leaves.Length is <2 or >8 || result.Leaves.Any(p=>p!="int"))
                throw Reject("expected records with integer leaves");
            inputGates=GatesFor(entry.Inputs[0], argument);
            resultGates=GatesFor(entry.Output, result);
            Input=argument;
            Result=result;
            functions=entry.Dependencies.ToDictionary(d=>d.Name,d=>d.Plan,StringComparer.Ordinal);
            MaximumRows=ColumnOperation.Capacity("int");
            length=N("Length");
            zero=C(0);
            input=N("Record",[..Gates("Source",argument.Leaves.Length), length, ..Gates("InputGate",inputGates)]);
            var returned=Expand(entry.Plan,[input],0);
            var expected=N("Record",[..Gates("Result",result.Leaves.Length),N("GroupCount"),..Gates("ResultGate",resultGates)]);
            if (loops!=2 || returned!=expected || obligations.Any(t=>!proved.Contains(t)))
                throw Reject("unproved result, completion or field order");
        }

        private Term Expand(Plan plan, Term[] arguments, int depth, bool insideLoop = false)
        {
            if (depth>48 || (budget-=plan.Steps.Length)<0 ||
                plan.Roots is not [var root] || root!=plan.Result || root!=plan.Steps.Length)
                throw Reject("expansion or completion roots");
            var rows = plan.Steps;
            var slots = new Term[rows.Length+1];
            for (int i=1; i<=rows.Length; ++i)
            {
                var step=plan.Steps[i-1];
                var a=step.Activity;
                if (step.Previous!=null || !step.Predecessors.IsDefaultOrEmpty || a.Effect!=Effect.Pure ||
                    !a.Groups.IsDefaultOrEmpty || (budget-=a.Inputs.Length+a.Guards.Length+a.After.Length)<0 ||
                    a.Guards.Length>32 || i==root && !a.Guards.IsEmpty)
                    throw Reject("ordered work, guards or expansion budget");
                for (int j=0; j<a.Inputs.Length; ++j)
                    foreach (int guard in rows[a.Inputs[j] - 1].Activity.Guards)
                        if (!a.Guards.Contains(guard) && !(a.Name=="Select" && j>0 &&
                            guard==(j==1 ? a.Inputs[0] : -a.Inputs[0])))
                            throw Reject("guard escapes branch");
                Term[] x=[..a.Inputs.Select(n=>slots[n])];
                Term[] after=[..a.After.Select(n=>slots[n])];
                Term? atKey = null;
                if (after.Length>0)
                {
                    if (Typed && insideLoop && a.Guards.IsEmpty && a.Name=="RecordReady" &&
                        after is [{Op:"PriorGate"} previous] && x is [{Op:"Record"} item])
                    {
                        slots[i]=N("ChildWrite",previous,item);
                        continue;
                    }
                    if (Typed && insideLoop && loops==2 && a.Guards.IsEmpty &&
                        a.Name=="Record" && after is [{Op:"InputGate" or "AtKey"} gate])
                        obligations.Add(N("ChildRead",gate,N("Record",x)));
                    else if (resultGates>0 && insideLoop && loops==2 && a.Guards.IsEmpty &&
                        a.Name.StartsWith("Field.",StringComparison.Ordinal) && after is [{Op:"CountReplace"} checkIndex])
                        atKey=checkIndex;
                    else if (a.Name is "CountAppend" or "CountReplace" && after is [var n,var k,{Op:"RecordReady"} ready]
                        && n==x[0] && k==x[1]) obligations.Add(ready);
                    else if (after is [var check] && (a.Name=="Record" && check.Op=="CountReplace" ||
                        !Typed && depth==0 && check.Op=="Require")) obligations.Add(check);
                    else throw Reject("extra ordering");
                }
                if (a.Form==Form.Argument) slots[i]=arguments[a.Literal!.Value];
                else if (a.Name.StartsWith("call.",StringComparison.Ordinal))
                    slots[i]=Expand(functions[a.Name[5..]],x,depth+1,insideLoop);
                else if ((depth==0 || Typed && !insideLoop) && a.Name.StartsWith("Iterate.",StringComparison.Ordinal))
                    slots[i]=Loop(functions[a.Name[8..]],x);
                else if ((a.Name.StartsWith("Field.",StringComparison.Ordinal) || a.Name.StartsWith("BlockField.",StringComparison.Ordinal))
                         && x is [{Op:"Record" or "BlockState"} record] &&
                         int.TryParse(a.Name.AsSpan(a.Name.IndexOf('.')+1),out int field))
                {
                    // The wire uses leaf offsets for record fields. A child
                    // record can occupy several leaves but only one argument.
                    if (record.Op=="Record")
                    {
                        string port=rows[a.Inputs[0]-1].Activity.Type;
                        if (!layouts.TryGetValue(port,out var layout))
                            layouts.Add(port,layout=RecordLayout.Ports(port).First().Layout);
                        int offset=field;
                        field=0;
                        while (field<layout.Fields.Length && layout.Fields[field].Offset!=offset) field++;
                        if (field==layout.Fields.Length) throw Reject("unknown field offset");
                    }
                    if ((uint)field>=record.Args.Length) throw Reject("unknown projection");
                    slots[i]=record.Args[field];
                    if (atKey != null)
                    {
                        if (slots[i].Op!="PriorGate") throw Reject("unexpected indexed completion");
                        slots[i]=N("AtKey",slots[i],atKey);
                    }
                }
                else slots[i]=(a.Name,x) switch
                {
                    ("Const",[]) when a.Type=="int" => C(a.Literal!.Value),
                    ("Bytes",[]) when a.Bytes!=null && a.Bytes.Equals(new ByteConstant(OwnedColumn.Empty("int"))) => N("Empty"),
                    ("Text",[]) when a.Text=="" => N("EmptyText"),
                    ("Utf8",[{Op:"EmptyText"}]) => N("EmptyOutput"),
                    ("Copy" or "Flag",[var v]) => v,
                    ("ByteCount",[{Op:"Input"}]) => length,
                    ("Truth",[{Op:"Const",Number:0}]) => N("False"),
                    ("IterationResult" or "BlockResult",[{Op:"False"},var value]) => N("Next",value),
                    ("Record" or "BlockState" or "RecordReady" or "CountAppend" or "CountReplace" or
                     "ColumnAppend.int" or "ColumnSet.int" or "ColumnGet.int" or "Require" or "Slice" or
                     "ByteAt" or "Byte" or "ConcatBytes" or "Select" or "Greater" or "Less" or "Same",_) => N(a.Name,x),
                    ("Add" or "Mul" or "Div" or "Mod" or "BitAnd" or "BitOr" or "BitXor",[_,_])
                        when a.Type=="int" => N(a.Name,x),
                    _=>throw Reject(a.Name)
                };
                if (!Typed && depth==0 && i==root && (after is not [{Op:"Require"}] || !proved.Contains(after[0])))
                    throw Reject("missing whole-record precondition");
            }
            return slots[root];
        }

        private Term Loop(Plan body, Term[] args)
        {
            if (++loops>(Typed ? 2 : 3) || args.Length<2) throw Reject("loop structure");
            var initial=args[1];
            int width=loops==3 ? Fields.Count : initial.Args.Length-1-resultGates;
            if (width is <2 or >8 || Typed && width != Result!.Leaves.Length) throw Reject("record width");
            if (loops==1)
            {
                if (args[0] is not {Op:"Const",Number:>=1 and <=4096} size ||
                    initial.Op!="BlockState" || initial.Args[width..].Any(t=>t!=zero) ||
                    initial.Args[..width].Any(t=>t!=N("Empty")))
                    throw Reject("zeroed array of two to eight integer fields");
                Groups=size.Number;
            }
            var columns=Enumerable.Range(0,width).Select(i=>Node("Column",i)).ToArray();
            var state=N("BlockState",[..columns,Size,..Gates("PriorGate",resultGates)]);
            var output=N("Prefix");
            var step=Expand(body,[loops==3 ? output : state,Index,..args.Skip(2)],1,true);
            if (step is not {Op:"Next",Args:[var next]}) throw Reject("early exit");
            if (loops==3)
            {
                if (args[0]!=N("GroupCount") || initial!=N("EmptyOutput") ||
                    next is not {Op:"ConcatBytes",Args:[var prefix,var row]} || prefix!=output)
                    throw Reject("expected output in key order");
                proved.Add(N("CountReplace",N("GroupCount"),Index));
                Encode(row,0);
                if (Output.Count*Groups>TextConstants.MaxBodyBytes) throw Reject("output capacity");
                Packed = Output.Count==width*sizeof(int);
                for (int i=0; Packed && i<Output.Count; ++i)
                {
                    int shift=(i%sizeof(int))*8;
                    var field=Node("Result",i/sizeof(int));
                    var part=shift==0 ? field : N("Div",field,C(1<<shift));
                    Packed = Output[i]==N("BitAnd",part,C(255)) || shift==24 && Output[i]==part;
                }
                return N("Output");
            }
            if (next.Op!="BlockState" || next.Args.Length!=width+1+resultGates) throw Reject("loop state");
            if (loops==1)
            {
                if (next.Args[width]!=N("CountAppend",Size,C(ColumnOperation.Capacity("int"))))
                    throw Reject("column length");
                for (int i=0;i<width;i++)
                    if (next.Args[i]!=N("ColumnAppend.int",columns[i],zero)) throw Reject("nonzero seed");
                CheckWrittenRow(next, Enumerable.Repeat(zero,width).ToArray());
                return Node("BlockState",0,[..columns,N("Initialized"),..Gates("InitialGate",resultGates)]);
            }
            if (initial!=N("BlockState",[..columns,N("Initialized"),..Gates("InitialGate",resultGates)]) ||
                next.Args[width] is not {Op:"CountReplace",Args:[var count,var key]} || count!=Size)
                throw Reject("expected the initialized array and one key");
            if (Typed)
            {
                if (args[0]!=length) throw Reject("iteration count differs from the input length");
                proved.Add(N("CountReplace",length,Index));
                AdmitReads(columns,key);
            }
            else
            {
                if (args[0] is not {Op:"Div",Args:[{Op:"Length"},{Op:"Const",Number:>=1 and <=64} stride]})
                    throw Reject("whole input rows");
                Stride=stride.Number;
                MaximumRows=TextConstants.MaxBodyBytes/Stride;
                var whole=N("Same",N("Mod",length,stride),zero);
                proved.Add(N("Require",whole,whole));
            }
            proved.Add(next.Args[width]);
            var values=new Term[width];
            Key=Expression(key,false,0);
            if (!Typed)
            {
                MaximumKey=Upper(Key);
                if (MaximumKey>=Groups) throw Reject("key outside group array");
            }
            for (int i=0;i<width;i++)
            {
                if (next.Args[i] is not {Op:"ColumnSet.int",Args:[var col,var at,var value]} ||
                    col!=columns[i] || at!=key) throw Reject("inconsistent writes");
                values[i]=value;
                var prior=N("ColumnGet.int",col,key);
                Term delta;
                string op;
                if (value is {Op:"Add",Args:[var a,var b]} && (a==prior || b==prior))
                    (op,delta)=("sum",a==prior ? b : a);
                else if (value is {Op:"Select",Args:[{Op:"Greater" or "Less"} test,var yes,var no]} &&
                         (yes==prior || no==prior) && test.Args[0]==yes && test.Args[1]==no)
                    (op,delta)=(test.Op=="Greater" ? "max" : "min",yes==prior ? no : yes);
                else throw Reject("non-associative or dependent update");
                var term=Expression(delta,false,0);
                if (Typed)
                {
                    Merges.Add((op,term));
                    continue;
                }
                long max=Upper(term);
                if (op=="sum") max*=MaximumRows;
                if (max>int.MaxValue) throw Reject("possible aggregate overflow");
                Fields.Add(new(op,term,(int)max,Upper(term)));
            }
            CheckWrittenRow(next, values);
            return N("BlockState",[..Gates("Result",width),N("GroupCount"),..Gates("ResultGate",resultGates)]);
        }

        private void Encode(Term row,int depth)
        {
            if (depth>64 || Output.Count>=64) throw Reject("output expression budget");
            if (row is {Op:"ConcatBytes",Args:[var a,var b]}) { Encode(a,depth+1); Encode(b,depth+1); }
            else if (row is {Op:"Byte",Args:[var value]})
            {
                var expr=Expression(value,true,0);
                if (Upper(expr)>255) throw Reject("output byte overflow");
                Output.Add(expr);
            }
            else throw Reject("fixed byte output");
        }

        private readonly Dictionary<Term,int> bounds=[];
        private int Upper(Term t) => bounds[t];
        private Term Expression(Term expr,bool output,int depth)
        {
            if (--budget<0 || depth>48) throw Reject("scalar expression budget");
            Term Bound(Term term,long max)
            {
                if (max>int.MaxValue) throw Reject("intermediate overflow");
                bounds[term]=(int)max;
                return term;
            }
            if (expr is {Op:"Const",Number:>=0}) return Bound(expr,expr.Number);
            if (output && expr is {Op:"ColumnGet.int",Args:[{Op:"Result"} column,var atKey]} && atKey==Index)
                return Bound(column,Fields[column.Number].Maximum);
            // A constant mask makes a signed load safe without a scan.
            // For an ordinary integer the complete detached snapshot
            // must establish its range before any optimized work starts.
            if (Typed && !output && expr is {Op:"BitAnd",Args:[var first,var second]})
            {
                if (first.Op=="Const") (first,second)=(second,first);
                if (first is {Op:"ColumnGet.int",Args:[{Op:"Source"} source,var atRow]} &&
                    atRow==Index && second is {Op:"Const",Number:>=0})
                    return Bound(N("BitAnd",Node("Load",source.Number),second),second.Number);
            }
            if (Typed && !output && expr is {Op:"ColumnGet.int",Args:[{Op:"Source"} columnAt,var rowIndex]} && rowIndex==Index)
            {
                RequiredBounds.Add(columnAt.Number);
                return Node("Load",columnAt.Number);
            }
            if (!Typed && !output && expr is {Op:"ByteAt",Args:[{Op:"Slice",Args:[{Op:"Input"},var at,{Op:"Const",Number:1}]},{Op:"Const",Number:0}]})
            {
                int offset=0;
                if (at is {Op:"Add",Args:[var start,{Op:"Const",Number:>=0} n]}) (at,offset)=(start,n.Number);
                if (offset>=Stride || at!=N("Mul",Index,C(Stride))) throw Reject("read outside the record");
                return Bound(Node("Load",offset),255);
            }
            if (expr.Args.Length!=2 || expr.Op is not ("Add" or "Mul" or "Div" or "Mod" or "BitAnd" or "BitOr" or "BitXor"))
                throw Reject("dependent expression "+expr.Op);
            var l=Expression(expr.Args[0],output,depth+1);
            var r=Expression(expr.Args[1],output,depth+1);
            if (expr.Op is "Div" or "Mod" && r is not {Op:"Const",Number:>0})
                throw Reject("fallible arithmetic");
            var term = N(expr.Op,l,r);
            return Typed ? term : Bound(term, BinaryMaximum(expr.Op, Upper(l), Upper(r)));
        }
    }
}
