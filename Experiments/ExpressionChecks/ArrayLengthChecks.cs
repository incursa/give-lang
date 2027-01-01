// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ArrayLengthChecks
{
    private const string Main = "Client.main";
    private const string Row = "private record Row{int hidden;int key;}";
    private const string Rows = "var rows=Append(Row[](),Row(10/n,7));";
    private const string Count = "return Count(rows);";
    private const string Last = "return rows[^1].key;";
    private const string First = "foreach(Row r in rows){return r.key;}return -1;";
    private static readonly SourceText Client = new(
        "namespace Client;import Lib;public int main(int n){return Inspect(n);}", "Client.gv");

    public static void Run()
    {
        Replay();
        Publication();
        Ordered();
        // A primitive column is strict. Demand for one leaf of a product
        // must still pay for that leaf, its ancestors and all their gates.
        Expect("", "var xs=Append(int[](),10/n);return Count(xs);", ScalarFailure.DivisionByZero);
        Expect(Row, "int v=10/n;var rows=Append(Row[](),Row(v,v));" + Last, ScalarFailure.DivisionByZero);
        Expect(Row, Rows + "return rows[0].hidden;", ScalarFailure.DivisionByZero);
        Expect(Row, Rows + Count, ScalarFailure.DivisionByZero, serial: true);
        Expect(Row, Rows + "return if(n==0){7}else{rows[^1].hidden};", 7);
        const string good = "var rows=Append(Row[](),Row(3,7));";
        Expect(Row, good + "var old=rows;rows=ReplaceAt(rows,0,Row(10/n,2));return old[^1].key;", 7);
        Expect(Row, good + "rows=ReplaceAt(rows,1,Row(0,4));" + Count, ScalarFailure.Bounds);
        Expect(Row, good + "rows=ReplaceAt(rows,-1,Row(0,4));" + Last, ScalarFailure.Bounds);
        Expect(Row, "var rows=Row[]();" + Count, 0);
        Expect(Row, "var rows=Row[]();" + First, -1);
        Expect(Row, "var rows=Row[]();" + Last, ScalarFailure.Bounds);
        Expect(Row, good + "return rows[^0].key;", ScalarFailure.Bounds);

        const string gate = "private record Row{int hidden;int key;requires Valid;}" +
            "private bool Valid(int hidden,int key){return ";
        const string bag = "private record Bag{Row[] items;int flag;requires Allowed;}" +
            "private bool Allowed(Row[] items,int flag){return flag>0;}";
        foreach (string read in new[] { Count, Last, First })
        {
            Expect(gate + "key>7;}", good + read, ScalarFailure.Contract);
            Expect(gate + "hidden>0;}", Rows + read, ScalarFailure.DivisionByZero);
            Expect(Row + bag, "var rows=Bag(Append(Row[](),Row(3,7)),n).items;" + read, ScalarFailure.Contract);
        }

        // Changing physical field order must not change which siblings run.
        foreach (bool first in new[] { false, true })
        {
            string record = first ? Row : "private record Row{int key;int hidden;}";
            string rows = first ? Rows : "var rows=Append(Row[](),Row(7,10/n));";
            Expect(record, rows + "return rows[0].key;", 7);
            Expect(record, rows + Count, 1);
            Expect(record, rows + Last, 7);
            Expect(record, rows + "return rows[Count(rows)-1].key;", 7);
            Expect(record, rows + First, 7, 1);
            Expect(record, rows + "int sum=0;foreach(var r in rows){sum+=r.key;}return sum;", 7, 1);
        }
        Expect(Row, good + "rows=Append(rows,Row(10/n,8));int z=0;foreach(Row r in rows){z+=r.key;break;}return z;", 7, 1);
        Expect(gate + "key>0;}", Rows + Last, 7);
        Expect(Row + bag, "var rows=Bag(Append(Row[](),Row(10/n,7)),1).items;" + Last, 7);
        const string nested = "private record Part{int hidden;int key;}private record Row{Part inner;int extra;}";
        const string parts = "var rows=Append(Row[](),Row(Part(10/n,7),4));";
        Expect(nested, parts + Count, 1);
        Expect(nested, parts + "return rows[^1].inner.key;", 7);
        Expect(nested, parts + "foreach(Row r in rows){return r.inner.key;}return 0;", 7, 1);
        RowSources();
        NestedRows();
        SingleFieldRows();
        UnrelatedEdits();
        Console.WriteLine("PASS array length, field demand, gates, publication and pinned replay");
    }

    private static void UnrelatedEdits()
    {
        // The 4 x 4 x 4 leaves occupy exactly 64 loop cells. No edit
        // below writes a Big array or requires a length cell for it.
        const string types = "private record A{int a;int b;int c;int d;}" +
            "private record B{A a;A b;A c;A d;}private record Big{B a;B b;B c;B d;}";
        const string loop = "var xs=Big[]();for(int i=0;i<1;i++){xs=xs;}return Count(xs);";
        Expect(types, loop, 0, 1);
        Expect(types + "private int Extra(int n){return Count(Append(int[](),n));}", loop, 0, 1);
        Expect(types + "private int Extra(int n){return Count(ReplaceAt(int[](),0,n));}", loop, 0, 1);
        Expect(types + "private record Tag{int id;}private int Extra(int n){return Count(Append(Tag[](),Tag(n)));}",
            loop, 0, 1);
        foreach (string name in new[] { "Append", "ReplaceAt" })
            Expect(types + $"private int {name}(int n){{return n;}}private int Extra(int n){{return {name}(n);}}",
                loop, 0, 1);
    }

    private static void RowSources()
    {
        // The array owns the row, so even Count must establish that the
        // selected row exists. It need not read an unrelated payload.
        const string rows = "var rows=Append(Row[](),Row(1/(1-n),7));";
        Expect(Row, "return Count(Append(Row[](),Row[]()[0]));", ScalarFailure.Bounds);
        Expect(Row, rows + "return Count(ReplaceAt(rows,0,rows[1]));", ScalarFailure.Bounds);
        foreach (string index in new[] { "n-1", "^n", "1/n-1" })
            Expect(Row, rows + $"return Count(Append(Row[](),rows[{index}]));",
                index == "1/n-1" ? ScalarFailure.DivisionByZero : ScalarFailure.Bounds, atOne: 1);
        Expect(Row, rows + "return Count(Append(Row[](),if(n==0){rows[0]}else{rows[1]}));",
            1, atOne: ScalarFailure.Bounds);

        // With n=0 the constructor must fail. With n=1 its gate succeeds
        // and the unrequested hidden field must stay dormant. Count observes
        // the same gate through a capture, a state transfer and a return.
        const string guarded = "private record Row{int hidden;int key;requires Valid;}" +
            "private bool Valid(int hidden,int key){return key>0;}";
        const string item = "Row(1/(1-n),n)";
        const string start = "var r=" + item + ";";
        const string loop = "for(int i=0;i<1;i++)";
        const string count = "return Count(Append(Row[](),r));";
        const string build = start + "var xs=Row[]();" + loop + "{";
        const string push = "xs=Append(xs,r);";
        const string done = "}return Count(xs);";

        Expect(guarded, start + count, ScalarFailure.Contract, atOne: 1);
        Expect(guarded, build + push + done, ScalarFailure.Contract, 1, atOne: 1);
        Expect(guarded, build + push + "return Count(xs);}return 0;", ScalarFailure.Contract, 1, atOne: 1);
        Expect(guarded, start + loop + "{r=r;}" + count, ScalarFailure.Contract, 1, atOne: 1);
        Expect(guarded, start + "for(int i=0;i<0;i++){r=Row(2,7);}" + count, ScalarFailure.Contract, atOne: 1);
        Expect(guarded, "var r=Row(2,7);" + loop + "{r=" + item + ";}" + count, ScalarFailure.Contract, 1, atOne: 1);
        Expect(guarded, start + loop + "{r=Row(2,7);}" + count, 1, 1, atOne: 1);
        const string pick = "private Row Pick(int n){" + loop + "{return " + item + ";}return Row(0,0);}";
        Expect(guarded + pick, "var r=Pick(n);" + count, ScalarFailure.Contract, 1, atOne: 1);

        // An unchosen row has no constructor obligation.
        Expect(guarded, build + "if(n==0){break;}" + push + done, 0, 1, atOne: 1);
        Expect(guarded, build + "if(n==0){return 7;}" + push + done, 7, 1, atOne: 1);
        Expect(guarded, build + "xs=Append(xs,if(n==0){Row(4,7)}else{r});" + done, 1, 1, atOne: 1);
    }

    private static void NestedRows()
    {
        // Reading only the outer length leaves both nested constructors
        // dormant. Once a nested row is itself appended, its own gate is due.
        const string row = "private record R{int hidden;int key;requires Valid;}" +
            "private bool Valid(int hidden,int key){return key>0;}";
        const string box = row + "private record B{R item;}";
        const string make = "var b=B(R(1/0,n));var boxes=Append(B[](),b);";
        const string count = "return Count(Append(R[](),boxes[0].item));";
        Expect(box, make + "return Count(boxes);", 1, atOne: 1);
        Expect(box, make + "return Count(Append(R[](),b.item));", ScalarFailure.Contract, atOne: 1);
        Expect(box, make + count, ScalarFailure.Contract, atOne: 1);
        Expect(box.Replace("key>0", "key==0"), make + count, 1, atOne: ScalarFailure.Contract);
        Expect(box, make + "return Count(Append(R[](),boxes[^1].item));", ScalarFailure.Contract, atOne: 1);
        Expect(box, make + "foreach(B v in boxes){return Count(Append(R[](),v.item));}return 0;",
            ScalarFailure.Contract, 1, atOne: 1);
        Expect(box, make + "foreach(B v in B[]()){" + count + "}return 7;", 7, atOne: 7);

        // A replacement must leave the original receiver and its gates intact.
        const string update = "var old=boxes;boxes=ReplaceAt(boxes,0,B(R(1/0,1-n)));";
        Expect(box, make + update + "return Count(Append(R[](),old[0].item));", ScalarFailure.Contract, atOne: 1);
        // Replacing an element still owes the previous constructor in the
        // same column. One input fails the old gate, the other the new gate.
        Expect(box, make + update + count, ScalarFailure.Contract, atOne: ScalarFailure.Contract);
        const string build = "private B[] Build(int n){for(int i=0;i<1;i++){return Append(B[](),B(R(1/0,n)));}return B[]();}";
        Expect(box + build, "var boxes=Build(n);var alias=boxes;return Count(Append(R[](),alias[0].item))+" +
            "Count(Append(R[](),boxes[^1].item));", ScalarFailure.Contract, 1, atOne: 2);

        // Each side is valid on exactly one input. An unused sibling (and
        // its 1/0 payload) must not run simply because another field is ready.
        const string pair = row + "private record Pair{int spare;R left;R right;}";
        const string source = "var pairs=Append(Pair[](),Pair(1/0,R(1/0,n),R(1/0,1-n)));var p=pairs[0];";
        Expect(pair, source + "return Count(Append(R[](),if(n==0){p.right}else{p.left}));", 1, atOne: 1);
        Expect(pair, source + "return Count(Append(R[](),if(n==0){p.left}else{p.right}));",
            ScalarFailure.Contract, atOne: ScalarFailure.Contract);
    }

    private static void SingleFieldRows()
    {
        // The record has a constructor and a separately demanded payload
        // even when the private representation needs only one data column.
        const string cell = "private record Cell{int value;}";
        const string source = "var xs=Append(Cell[](),Cell(1/n));";
        Expect(cell, source + "return Count(xs);", 1, atOne: 1);
        Expect(cell, source + "foreach(var c in xs){return 7;}return 0;", 7, 1, atOne: 7);
        Expect(cell, source + "return xs[^1].value;", ScalarFailure.DivisionByZero, atOne: 1);
        const string checkedCell = "private record Cell{int value;requires Valid;}" +
            "private bool Valid(int value){return value>0;}";
        Expect(checkedCell, source + "return Count(xs);", ScalarFailure.DivisionByZero, atOne: 1);
        Expect(checkedCell, "return Count(Append(Cell[](),Cell(n)));", ScalarFailure.Contract, atOne: 1);
        const string box = checkedCell + "private record Box{Cell item;}";
        const string outer = "var boxes=Append(Box[](),Box(Cell(n)));";
        Expect(box, outer + "return Count(boxes);", 1, atOne: 1);
        Expect(box, outer + "return Count(Append(Cell[](),boxes[0].item));", ScalarFailure.Contract, atOne: 1);
    }

    // Compile the same function as a scalar main, an imported helper and
    // a sealed private-array module. Only the scalar result crosses the ABI.
    private static void Expect(string declarations, string body, object expected, int visits = 0,
        bool serial = false, object? atOne = null)
    {
        string Source(string owner, string name) => $"namespace {owner};{declarations}public " +
            (serial ? "serial " : "") + $"int {name}(int n){{{body}}}";
        SourceText local = new(Source("Client", "main"), "Client.gv");
        SourceText lib = new(Source("Lib", "Inspect"), "Lib.gv");
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(local));
        if (analysis.Scalar == null) throw new Exception(local.Text + "\n" + string.Join("\n", analysis.Diagnostics));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
        var wire = GiveModule.Create("Lib", [lib]).Write();
        var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        var source = new GivePackage([Client, lib], entries: [Main]).Model.Write();
        var linked = new GivePackage([Client], modules: [pin], entries: [Main]).Model.Write();
        if (!source.SequenceEqual(linked)) throw new Exception("Source and sealed plans disagree: " + local.Text);
        var runner = Runner(linked);
        foreach (bool guided in new[] { false, true })
        {
            Check("scalar", (n, q) => guided ? ScalarRunner.Run(scalar, n, default, q) : ScalarRunner.RunChecked(scalar, n, default, q));
            Check("package", (n, q) => guided ? runner.Run([n], default, q) : runner.RunChecked([n], default, q));
        }

        void Check(string path, Func<int, IterationOptions, object> read)
        {
            Sample(0, expected);
            if (atOne != null) Sample(1, atOne);

            void Sample(int input, object wanted)
            {
                int seen = 0;
                var options = new IterationOptions(2, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                object actual = Observe(() => read(input, options));
                if (!wanted.Equals(actual) || visits != seen)
                    throw new Exception($"{path} at {input} expected {wanted}/{visits}, got {actual}/{seen}: {local.Text}");
            }
        }
    }

    private static object Observe(Func<object> read)
    {
        try { return read(); }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
    }

    private static EntryRunner Runner(byte[] wire) =>
        new(EntryPackage.Read(wire).Link([Main], [])[Main], (_, _) => throw new Exception("Unexpected host"));

    private static void Publication()
    {
        SourceText file = new("namespace Client;public record Row{int hidden;int key;}" +
            "public Row main(int n){" + Rows + "return rows[0];}", "Client.gv");
        var runner = Runner(new GivePackage([file], recordEntries: [Main]).Model.Write());
        foreach (bool guided in new[] { false, true })
        {
            object Run(int n) => Observe(() => guided ? runner.Run([n]) : runner.RunChecked([n]));
            if (Run(1) is not PublishedRecord r || !r.Fields["hidden"].Equals(10) || !r.Fields["key"].Equals(7) ||
                !Run(0).Equals(ScalarFailure.DivisionByZero)) throw new Exception("Partial record publication");
        }
        SourceText constant = new("namespace Client;" + Row +
            "private const Row[] All=Append(Row[](),Row(1/0,7));public int main(int n){return Count(All);}", "Client.gv");
        try { _ = new GivePackage([constant], entries: [Main]); }
        catch (InvalidDataException e) when (e.Message.Contains("GV2015", StringComparison.Ordinal)) { return; }
        throw new Exception("Published an incomplete array constant");
    }

    private static void Ordered()
    {
        SourceText log = new("namespace Log;ordered audit int Put(int x);public int Save(int x){return Put(x);}", "Log.gv");
        HostBinding grant = new(new("host.Log.Put", ["int"], "int", Effect.Ordered, "audit"), "ledger");
        // Save(n) has no data edge from the invalid replacement. Only the
        // serial predecessor can prevent this otherwise independent write.
        foreach (bool failed in new[] { false, true })
        {
            string body = failed ? "var rows=ReplaceAt(Row[](),0,Row(1,2));return Save(n);"
                : "var rows=Append(Row[](),Row(Save(n),7));return Count(rows);";
            SourceText app = new("namespace Client;import Log;" + Row + "public " +
                (failed ? "serial " : "") + "int main(int n){" + body + "}", "Client.gv");
            var model = EntryPackage.Read(new GivePackage([log, app], entries: [Main]).Model.Write());
            var entry = model.Link([Main], [grant])[Main];
            foreach (bool guided in new[] { false, true })
            {
                List<int> seen = [];
                var runner = new EntryRunner(entry, (_, args) => { seen.Add((int)args.Single()); return 3; });
                object value = Observe(() => guided ? runner.Run([4]) : runner.RunChecked([4]));
                if (failed ? !value.Equals(ScalarFailure.Bounds) || seen.Count != 0 : !value.Equals(1) || seen is not [4])
                    throw new Exception($"Array effects: {value}, [{string.Join(", ", seen)}]");
            }
        }
    }

    // Original b100aeb artifact. Its ColumnCount.int demanded the hidden
    // column. Recompiling its source under a new policy would change behavior.
    private static void Replay()
    {
        const string hash = "d8873d63442d69e640def5205dae275eab85b74c490fca0a47ca8f6cdb86ee32";
        const string package = "d93c4d92006f1a32fe76e2c03b7cc9c1b62ac9cb60dd367f86700e3da2dc627f";
        const string archive = """
            {"schema":"give.module.v14","name":"Lib","sources":["namespace Lib;private record Row{int hidden;int key;}public int Inspect(int n){var rows=Append(Row[](),Row(10/n,7));return Count(rows);}"],"types":[],"exports":[{"name":"Inspect","result":"int","constant":false,"parameters":[{"name":"n","type":"int"}]}]}
            """;
        var bytes = Encoding.UTF8.GetBytes(archive);
        var pin = GiveModule.Read(bytes, hash);
        var wire = new GivePackage([Client], modules: [pin], entries: [Main]).Model.Write();
        if (!bytes.SequenceEqual(pin.Write()) || Convert.ToHexStringLower(SHA256.HashData(wire)) != package)
            throw new Exception("Archived array module changed on replay");
        var runner = Runner(wire);
        foreach (bool guided in new[] { false, true })
        {
            object Run(int n) => Observe(() => guided ? runner.Run([n]) : runner.RunChecked([n]));
            if (!Run(0).Equals(ScalarFailure.DivisionByZero) || !Run(1).Equals(1))
                throw new Exception("Archived count changed behavior");
        }
    }
}
