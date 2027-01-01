// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.Library;
using Monad.MapExecution;

internal static class ColumnUpdateCilChecks
{
    private delegate int Kernel(long[] input, out long result);
    private static readonly Activity Input = new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
    private static Activity Data(byte[] bytes) =>
        new(2, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new(bytes) };

    internal static void Run()
    {
        var main = Compile("""
            record Query { int i; int v; int j; }
            int main(Query q) {
                var old = Append(Append(int[](),3),5);
                var next = ReplaceAt(old,q.i,q.v);
                return next[q.j]+old[q.j];
            }
            """);
        var run = Deploy(main, 0);
        int[] positions = [int.MinValue, -1, 0, 1, 2, int.MaxValue];
        foreach (int i in positions)
        foreach (int v in new[] { int.MinValue, -7, 0, int.MaxValue })
        foreach (int j in positions)
        {
            long prior = j == 0 ? 3 : 5;
            long sum = (i == j ? v : prior) + prior;
            int status = i is < 0 or > 1 || j is < 0 or > 1 ? 3 : sum > int.MaxValue ? 1 : 0;
            Check(main, run, [i, v, j], status, status == 0 ? sum : 0);
        }

        // Two writes to the same row, a dynamic append, old and intermediate
        // snapshots, an untouched literal row and an unselected failed edit.
        Cases(Compile("""
            namespace Demo;
            private const int[] Base = Append(Append(int[](),3),5);
            private void Put(mut int[] a,int i,int v) { a=ReplaceAt(a,i,v); }
            public int main(int n) {
                var a=Base;
                Put(mut a,n,7);
                var first=a;
                Put(mut a,n,9);
                var next=Append(a,n);
                return if(n==-1){Base[0]}else{
                    Base[n]+first[n]*10+next[0]*100+next[1]*1000+next[2]+Count(next)
                };
            }
            """), 1, (-1, 0, 3), (0, 0, 5976), (1, 0, 9379), (2, 3, 0), (0, 0, 5976));

        // Evaluating the new value precedes the Set bounds check. Count
        // still demands the failed update, including when the row is hidden.
        Cases(Compile("""
            int main(int n) {
                var xs=Append(int[](),n);
                var changed=ReplaceAt(xs,n,42/(n-1));
                return if(n<0){Count(xs)}else{Count(ReplaceAt(changed,0,3))};
            }
            """), 0, (-1, 0, 1), (0, 0, 1), (1, 2, 0), (2, 3, 0));

        // Malformed bytes are only observable when selected. An operand
        // fault wins over validation, which wins over an invalid index.
        Cases(new(Plan.Create([
            Input, Data([]),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(4, Form.Apply, "Sub", "int", [1, 3], [], []),
            new(5, Form.Apply, "Div", "int", [3, 4], [], []),
            new(6, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 5], [1], []),
            new(7, Form.Apply, "ColumnCount.int", "int", [6], [1], []),
            new(8, Form.Select, "Select", "int", [1, 7, 3], [], [])
        ], 8)), 0, (0, 0, 1), (1, 2, 0), (2, 5, 0), (int.MinValue, 1, 0));

        Cases(new(Plan.Create([
            Input, Data(OwnedColumn.Empty("int")),
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
            new(4, Form.Apply, "Require", "bytes", [1, 3], [], []),
            new(5, Form.Apply, "Copy", "bytes", [4], [], []),
            new(6, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(7, Form.Apply, "ColumnGet.int", "int", [5, 6], [], [])
        ], 7)), 0, (0, 4, 0), (int.MinValue, 0, int.MinValue), (int.MaxValue, 0, int.MaxValue));

        // A completion dependency precedes an otherwise failing empty Set.
        // Neither fault can leak from a skipped edit into the fallback.
        Cases(new(Plan.Create([
            Input, Data(OwnedColumn.Empty("int")),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            new(4, Form.Apply, "Sub", "int", [1, 3], [], []),
            new(5, Form.Apply, "Div", "int", [3, 4], [], []),
            new(6, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 3], [1], [5]),
            new(7, Form.Apply, "ColumnCount.int", "int", [6], [1], []),
            new(8, Form.Select, "Select", "int", [1, 7, 3], [], [])
        ], 8)), 0, (0, 0, 1), (1, 2, 0), (2, 3, 0));

        // Literal plus one cell just fits. A second append must fail only
        // along its selected demand path.
        byte[] full = new byte[TextConstants.MaxBodyBytes - 4];
        OwnedColumn.Empty("int").CopyTo(full, 0);
        int length = (full.Length - 44) / 4;
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(40), length);
        Cases(new(Plan.Create([
            Input, Data(full),
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []),
            new(4, Form.Apply, "ColumnCount.int", "int", [3], [], []),
            new(5, Form.Apply, "ColumnAppend.int", "bytes", [3, 1], [1], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [5], [1], []),
            new(7, Form.Select, "Select", "int", [1, 6, 4], [], [])
        ], 7)), 0, (0, 0, length+1), (1, 5, 0));

        // Select either the last available cell or the full column.
        // Only the latter choice makes the following append too large.
        Cases(new(Plan.Create([
            Input, Data(full),
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [1], []),
            new(4, Form.Select, "Select", "bytes", [1, 3, 2], [], []),
            new(5, Form.Apply, "ColumnAppend.int", "bytes", [4, 1], [], []),
            new(6, Form.Apply, "ColumnCount.int", "int", [5], [], [])
        ], 6)), 0, (0, 0, length+1), (1, 5, 0));

        Inserts();
        Joins();
        Cases(Chain(32, 1), 0, (0, 0, 0), (31, 0, 31), (32, 3, 0));
        foreach (var oversized in new[] { Chain(33, 1), Chain(32, 130) })
            try { Cil.EmitNumeric(oversized); throw new Exception("Unbounded edit expansion."); }
            catch (InvalidDataException e) when (e.Message.Contains("GV3011")) { }
    }

    private static void Inserts()
    {
        // Search the original and the changed keys at distinct sites of
        // one retained step. The value column grows under the same guard.
        var lookup = Compile("""
            namespace Prices;
            private const char[] Keys=Append(Append(char[](),'A'),'🚆');
            private const int[] Rates=Append(Append(int[](),-7),11);
            private int Find(char[] keys,char key) {
                var found=-1;
                for(var j=0;j<Count(keys);j++) {
                    if(keys[j]==key){found=j;break;}
                }
                return found;
            }
            public int main(char k) {
                var ok=Require(Find(Keys,k)<0,true);
                var keys=if(ok){Append(Keys,k)}else{Keys};
                var values=if(ok){Append(Rates,42)}else{Rates};
                return values[Find(keys,k)]+Count(Keys)+Rates[0];
            }
            """);
        var run = Deploy(lookup, 2);
        foreach (int key in new[] { 0, 65, 0xd7ff, 0xe000, 0x1f686, 0x10ffff, 65 })
        {
            bool duplicate = key is 65 or 0x1f686;
            Check(lookup, run, [key], duplicate ? 4 : 0, duplicate ? 0 : 37);
        }
        foreach (int invalid in new[] { -1, 0xd800, 0xdfff, 0x110000 })
            if (run([invalid], out long payload) != 5 || payload != 0)
                throw new Exception("Invalid Unicode scalar accepted by numeric ABI.");

        // Choosing the shorter history must not expose a phantom row.
        Cases(Compile("""
            namespace Letters;
            private const char[] Keys=Append(char[](),'A');
            public int main(int n) {
                var xs=if(n>0){Append(Keys,'🚆')}else{Keys};
                var ys=ReplaceAt(xs,1,'𐀀');
                return if(ys[1]=='𐀀' && xs[1]=='🚆'){Count(Keys)}else{0};
            }
            """), 1, (-1, 3, 0), (0, 3, 0), (1, 0, 1));

        // Changing row counts feed a later Set, a second append and reads
        // in a loop. Invalid Set must fail before the following append.
        Cases(Compile("""
            int main(int n) {
                var a=Append(int[](),3);
                var b=if(n>0){Append(a,5)}else{a};
                var c=ReplaceAt(b,n,7);
                var d=Append(c,11);
                var total=0;
                for(var i=0;i<Count(d);i++){total=total+d[i];}
                return total+100*Count(b)+10*a[0];
            }
            """), 0, (-1, 3, 0), (0, 0, 148), (1, 0, 251), (2, 3, 0));

        // An invalid captured edit is not demanded by zero visits.
        Cases(Compile("""
            int main(int n) {
                var a=ReplaceAt(int[](),0,1);
                var total=7;
                for(var i=0;i<n;i++){total=total+Count(a);}
                return total;
            }
            """), 0, (-1, 0, 7), (0, 0, 7), (1, 3, 0));

        // A bad scalar in the source cannot be repaired by overwriting it.
        byte[] corrupt = OwnedColumn.Append("char", OwnedColumn.Empty("char"), new Rune(65));
        BinaryPrimitives.WriteInt32LittleEndian(corrupt.AsSpan(44), 0xd800);
        Cases(new(Plan.Create([
            Input, Data(corrupt),
            new(3, Form.Constant, "Const", "char", [], [], [], Literal: 65),
            new(4, Form.Apply, "ColumnSet.char", "bytes", [2, 1, 3], [-1], []),
            new(5, Form.Apply, "ColumnCount.char", "int", [4], [-1], []),
            new(6, Form.Select, "Select", "int", [1, 1, 5], [], [])
        ], 6)), 0, (0, 5, 0), (1, 0, 1));
    }

    private static void Joins()
    {
        // Two calls to the same search step capture equal key bytes through
        // different definitions. The condition must still enforce the contract.
        Cases(Compile("""
            namespace Rates;
            private const char[] Keys=Append(Append(char[](),'A'),'🚆');
            private const int[] Values=Append(Append(int[](),-7),11);
            private int Locate(char[] keys,char k) {
                var found=-1;
                for(var i=0;i<Count(keys);i++) {
                    if(keys[i]==k){found=i;break;}
                }
                return found;
            }
            public int main(int n) {
                var k=if(n==0){'A'}else{if(n==1){'🚆'}else{'?'}};
                var index=Locate(Keys,k);
                var ok=Require(index>=0,true);
                var selected=if(ok){Keys}else{Keys};
                var next=if(ok){ReplaceAt(Values,index,42)}else{Values};
                return next[Locate(selected,k)]+Values[index];
            }
            """), 2, (0, 0, 35), (1, 0, 53), (2, 4, 0));

        // An earlier selection can occur in either arm of a later one.
        // At zero, evaluating the other arm would divide by zero.
        Cases(Compile("""
            namespace Edits;
            private const int[] Base=Append(Append(int[](),3),5);
            public int main(int n) {
                var first=if(n==0){ReplaceAt(Base,0,11)}else{Base};
                var next=if(n>0){ReplaceAt(first,1,24/n)}else{first};
                return next[0]+100*next[1]+Base[0];
            }
            """), 1, (-1, 0, 506), (0, 0, 514), (2, 0, 1206), (1, 0, 2406));

        // Distinct appended values but identical extents. The selected
        // update is still demanded for Count even if its value is hidden.
        Cases(Compile("""
            namespace Edits;
            private const int[] Base=Append(int[](),3);
            public int main(int n) {
                var first=if(n>0){Append(Base,12/n)}else{Append(Base,1/(n+1))};
                var next=ReplaceAt(first,0,7);
                return if(n==-1){Count(next)}else{Count(next)+first[0]+next[0]+next[1]};
            }
            """), 1, (-2, 0, 11), (-1, 2, 0), (0, 0, 13), (2, 0, 18), (3, 0, 16));

        // No signed int can be mistaken for the internal base-load marker.
        Cases(Compile("""
            int main(int n) {
                var a=Append(int[](),0);
                var next=if(n<0){ReplaceAt(a,0,n)}else{Append(int[](),n)};
                return next[0];
            }
            """), 0, (int.MinValue, 0, int.MinValue), (-1, 0, -1), (0, 0, 0), (int.MaxValue, 0, int.MaxValue));

        // The join is a completion predecessor on both paths. Selecting
        // unobserved opaque bytes cannot itself validate them. On the
        // other arm the update must fault before the later division.
        Cases(new(Plan.Create([
            Input, Data([]),
            new(3, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(4, Form.Apply, "ColumnSet.int", "bytes", [2, 1, 1], [1], []),
            new(5, Form.Select, "Select", "bytes", [1, 4, 2], [], []),
            new(6, Form.Apply, "Div", "int", [1, 3], [1], [5]),
            new(7, Form.Select, "Select", "int", [1, 6, 1], [], [5])
        ], 7)), 0, (0, 0, 0), (1, 5, 0));

        // Even identical alternatives count toward the path bound.
        var same = new List<Activity> { Input, Data(OwnedColumn.Empty("int")),
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []) };
        for (int i = 0; i < 32; i++)
            same.Add(new(same.Count+1, Form.Select, "Select", "bytes", [1, same.Count, same.Count], [], []));
        try { Cil.EmitNumeric(new ScalarPlan(Plan.Create([.. same], 1))); throw new Exception("Ignored dormant join limit."); }
        catch (InvalidDataException e) when (e.Message.Contains("GV3011")) { }

        // Branch expansion is bounded even for a small, heavily shared DAG.
        var dag = new List<Activity> { Input, Data(OwnedColumn.Empty("int")),
            new(3, Form.Apply, "ColumnAppend.int", "bytes", [2, 1], [], []) };
        for (int i = 0; i < 12; i++)
            dag.Add(new(dag.Count+1, Form.Select, "Select", "bytes", [1, dag.Count, dag.Count], [], []));
        dag.Add(new(dag.Count+1, Form.Apply, "ColumnGet.int", "int", [dag.Count, 1], [], []));
        try { Cil.EmitNumeric(new ScalarPlan(Plan.Create([.. dag], dag.Count))); throw new Exception("Unbounded column joins."); }
        catch (InvalidDataException e) when (e.Message.Contains("GV3011")) { }
    }

    private static ScalarPlan Chain(int edits, int reads)
    {
        var activities = new List<Activity> { Input, Data(OwnedColumn.Empty("int")) };
        for (int i = 0; i < edits; i++)
            activities.Add(new(activities.Count + 1, Form.Apply, "ColumnAppend.int", "bytes", [activities.Count, 1], [], []));
        int source = activities.Count;
        for (int i = 0; i < reads; i++)
            activities.Add(new(activities.Count + 1, Form.Apply, "ColumnGet.int", "int", [source, 1], [],
                i == 0 ? [] : [activities.Count]));
        return new(Plan.Create([.. activities], activities.Count));
    }

    private static ScalarPlan Compile(string code)
    {
        var bound = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(code, "Edits.gv")));
        return bound.Scalar ?? throw new Exception(string.Join(", ", bound.Diagnostics));
    }

    private static Kernel Deploy(ScalarPlan plan, int fields)
    {
        byte[] image = Cil.EmitNumeric(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())));
        if (!image.AsSpan().SequenceEqual(Cil.EmitNumeric(plan))) throw new Exception("Unstable column edits.");
        using var pe = new PEReader(new MemoryStream(image));
        var metadata = pe.GetMetadataReader();
        if (metadata.MethodDefinitions.Count != 1 || metadata.MemberReferences.Count != 0 ||
            metadata.FieldDefinitions.Count != fields)
            throw new Exception("Expected only Run and immutable literal data.");
        var run = Assembly.Load(image).GetType("Give.Generated.Numeric")!.GetMethod("Run")!.CreateDelegate<Kernel>();
        int width = plan.InputLayout?.Leaves.Length ?? 1;
        for (int i = 0; i < width; i++)
        {
            var invalid = new long[width];
            invalid[i] = 1L << 32;
            if (run(invalid, out long value) != 5 || value != 0) throw new Exception("Invalid numeric input accepted.");
        }
        return run;
    }

    private static void Cases(ScalarPlan plan, int fields, params (int Input, int Status, long Value)[] cases)
    {
        var run = Deploy(plan, fields);
        foreach (var (input, status, value) in cases) Check(plan, run, [input], status, value);
    }

    private static void Check(ScalarPlan plan, Kernel run, long[] cells, int status, long value)
    {
        object input = plan.InputLayout is { } record ? new PublishedRecord(record.Name,
            record.Fields.ToDictionary(f => f.Name, f => (object)(int)cells[f.Offset])) :
            plan.Input == "char" ? new Rune((int)cells[0]) : (int)cells[0];
        (int, long) Reference(bool prepared)
        {
            try { return (0, (int)(prepared ? ScalarRunner.Run(plan, input) : ScalarRunner.RunChecked(plan, input))); }
            catch (OverflowException) { return (1, 0); }
            catch (DivideByZeroException) { return (2, 0); }
            catch (ArgumentOutOfRangeException) { return (3, 0); }
            catch (ContractException) { return (4, 0); }
            catch (InvalidDataException) { return (5, 0); }
        }
        int error = run(cells, out long actual);
        var checkedResult = Reference(false);
        var preparedResult = Reference(true);
        if ((error, actual) != (status, value) || checkedResult != (status, value) || preparedResult != (status, value))
            throw new Exception($"Edit [{string.Join(',', cells)}] expected {(status,value)}, " +
                $"checked {checkedResult}, prepared {preparedResult}, CIL {(error,actual)}.");
    }
}
