// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class ReaderChecks
{
    private static ScalarPlan Compile(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(source, "Reader.gv")));
        return analysis.Scalar ?? throw new InvalidOperationException(source + " " + string.Join(" ", analysis.Diagnostics));
    }

    private static FrozenTable Table(byte[] bytes, params (int Start, int Length, string Type)[] windows)
    {
        var blob = new FrozenBlob(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        using var frame = new MemoryStream();
        var index = FrozenTable.Create(frame, [.. windows.Select(w => new FrozenBinding(blob, w.Type, w.Start, w.Length))],
            _ => new MemoryStream(bytes, false), new());
        frame.Position = 0;
        return FrozenTable.Load(frame, index.Pin, new());
    }

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        void Reject(Action action, string match = "")
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(match, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Missing refusal " + match);
        }
        static FrozenRunner Bind(ScalarPlan plan, FrozenTable table)
        {
            var reader = FrozenReader.Create(plan, table.Index);
            return new(reader, table, reader.Pin);
        }
        static object RunMode(FrozenRunner runner, bool guided, params object[] args) =>
            guided ? runner.Run(args) : runner.RunChecked(args);

        string raw = FrozenReference.RawBytesTypeId;
        var table = Table([11, 22, 33, 44], (1, 2, raw));
        var plan = Compile("int main(bytes q){return q[0];}");
        var reader = FrozenReader.Create(plan, table.Index);
        var old = FrozenReader.Create(ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write())), table.Index);
        Check(reader.Pin == old.Pin && reader.Inputs.IsEmpty && reader.Plan.Write() == plan.Write(), "canonical plan");
        // Independent Python hashlib vector for the canonical checked plan and frame.
        const string approved = "4dbcb736e12749efb004fa5bfcf6fa7c720112bbba4f4f114d448e220019a631";
        Check(reader.Pin == approved, "approval framing");
        var runner = new FrozenRunner(reader, table, approved);
        Check((int)runner.Run() == 22 && (int)runner.RunChecked() == 22, "no arguments");
        Reject(() => runner.Run([123]), "dynamic arguments");
        Reject(() => reader.Validate(table, table.Index.Pin), "Unapproved");
        Reject(() => new FrozenRunner(reader, table, null!), "Unapproved");
        Reject(() => new FrozenRunner(FrozenReader.Create(Compile("int main(bytes q){return q[1];}"), table.Index),
            table, reader.Pin), "Unapproved");
        var changed = Table([11, 22, 33, 45], (1, 2, raw));
        Reject(() => new FrozenRunner(reader, changed, reader.Pin), "Stale");
        Reject(() => new FrozenRunner(FrozenReader.Create(plan, changed.Index), changed, reader.Pin), "Unapproved");
        Reject(() => FrozenReader.Create(plan, Table([1], (0, 1, new string('0', 64))).Index), "raw bytes");

        // Tampering with public metadata snapshots cannot redirect an approved use.
        ImmutableCollectionsMarshal.AsArray(reader.References)![0] = default;
        ImmutableCollectionsMarshal.AsArray(reader.Plan.Body.Steps)![0] = null!;
        ImmutableCollectionsMarshal.AsArray(plan.Body.Steps)![0] = null!;
        Check((int)new FrozenRunner(reader, table, reader.Pin).Run() == 22, "detached approval");

        const string query = "record Q{bytes a; int i; bytes b; bool ok; int j;}";
        var pair = Table([11, 22, 33, 44], (0, 2, raw), (2, 2, raw));
        var reverse = Table([11, 22, 33, 44], (2, 2, raw), (0, 2, raw));
        var onlyBytes = Compile("record Pair{bytes a; bytes b;} int main(Pair q){return q.a[0]+q.b[0];}");
        var both = Bind(onlyBytes, pair);
        Check((int)both.Run() == 44 && (int)both.RunChecked() == 44, "bytes-only record");
        var aliases = Bind(onlyBytes, Table([11, 22], (0, 2, raw), (0, 2, raw)));
        Check((int)aliases.Run() == 22 && (int)aliases.RunChecked() == 22, "repeated slot");
        var unused = Compile("record Pair{bytes a; bytes b;} int main(Pair q){return q.a[0];}");
        Reject(() => FrozenReader.Create(unused, table.Index), "one raw binding");
        Reject(() => FrozenReader.Create(unused, Table([11, 22], (0, 1, raw), (1, 1, new string('1', 64))).Index),
            "raw bytes");
        var validated = Bind(Compile("""
            record Key{bytes data; int n; requires Positive;}
            bool Positive(bytes data,int n){return n>0;}
            int main(Key q){return q.data[0];}
            """), table);
        foreach (bool guided in new[] { false, true })
        {
            Check((int)RunMode(validated, guided, 1) == 22, "record validation");
            try { RunMode(validated, guided, 0); throw new Exception("Record validation skipped"); }
            catch (ContractException) { checks++; }
        }
        var choice = Compile(query + """
            int main(Q q){
                var source=if(q.ok){if(q.i==0){q.a}else{q.b}}else{q.a};
                var guarded=Require(q.j>=0,source);
                return guarded[q.j];
            }
            """);
        var selection = FrozenReader.Create(choice, pair.Index);
        Check(selection.Inputs is ["int", "bool", "int"] && selection.References.Length == 2, "ordinal order");
        Reject(() => FrozenReader.Create(choice, table.Index), "one raw binding");
        Reject(() => FrozenReader.Create(old.Plan, pair.Index), "one raw binding");
        Reject(() => selection.Validate(reverse, selection.Pin), "Stale");
        var reversed = FrozenReader.Create(choice, reverse.Index);
        Reject(() => reversed.Validate(reverse, selection.Pin), "Unapproved");
        ImmutableCollectionsMarshal.AsArray(selection.Inputs)![1] = "int";
        var select = new FrozenRunner(selection, pair, selection.Pin);
        var flipped = new FrozenRunner(reversed, reverse, reversed.Pin);
        foreach (bool guided in new[] { false, true })
        {
            Check((int)RunMode(select, guided, 0, true, 0) == 11 && (int)RunMode(select, guided, 1, true, 1) == 44 &&
                (int)RunMode(select, guided, 1, false, 1) == 22 && (int)RunMode(flipped, guided, 0, true, 0) == 33, "choice");
            try { RunMode(select, guided, 1, true, -1); throw new Exception("Missing failed validation"); }
            catch (ContractException) { checks++; }
        }

        const string fields = "record Q{bytes data; int i; int j;}";
        foreach (var (expr, code) in new (string, int)[]
        {
            ("ByteAt(q.data,q.i)",5), ("q.data[q.i]",3), ("ByteCount(Slice(q.data,q.i,q.j))",3),
            ("ByteAt(Require(q.j>0,q.data),q.i)",4), ("if(q.j==0){9}else{q.data[q.i]}",0),
            ("1/q.j+q.data[q.i]",2), ("q.data[q.i]+1/q.j",3)
        })
        {
            var test = Compile(fields + "IntResult main(Q q){return Attempt(" + expr + ");}");
            var read = Bind(test, table);
            var ordinary = new PublishedRecord("Q", new Dictionary<string, object>
            { ["data"] = new byte[] { 22, 33 }, ["i"] = 3, ["j"] = 0 });
            var expected = (PublishedResult)ScalarRunner.RunChecked(test, ordinary);
            Check(expected.Error == code && expected.Equals(read.Run([3, 0])) &&
                expected.Equals(read.RunChecked([3, 0])), expr);
        }

        var all = Compile("""
            record Key{int i; bytes data; bool ok;}
            record Q{sbyte s; byte b; short a; ushort h; Key key; uint u; long l; ulong v; bit flag; char c;}
            int main(Q q){return q.key.data[q.key.i];}
            """);
        var types = FrozenReader.Create(all, table.Index);
        Check(types.Inputs is ["sbyte", "byte", "short", "ushort", "int", "bool", "uint", "long", "ulong", "bit", "char"],
            "flattened inputs");
        var typed = Bind(all, table);
        object[] valid = [(sbyte)-1,(byte)2,(short)-3,(ushort)4,1,true,uint.MaxValue,long.MinValue,
            ulong.MaxValue,new Bit(1),new Rune(0x1f600)];
        Check((int)typed.Run(valid) == 33 && (int)typed.RunChecked(valid) == 33, "all fields");
        for (int i = 0; i < valid.Length; i++)
        {
            object[] bad = [.. valid];
            bad[i] = i == 4 ? (object)1L : 1;
            Reject(() => typed.Run(bad), "declared parameter");
            Reject(() => typed.RunChecked(bad), "declared parameter");
        }
        valid[^1] = null!;
        Reject(() => typed.Run(valid), "declared parameter");
        Reject(() => typed.RunChecked(), "dynamic arguments");
        Reject(() => FrozenReader.Create(Compile("int main(int n){return n;}"), table.Index), "record input");
        Reject(() => FrozenReader.Create(Compile("record R{bytes data; lines hidden;} int main(R r){return 1;}"),
            table.Index), "dynamic arguments");
        foreach (string source in new[]
        {
            "bytes main(bytes q){return q;}",
            "int main(bytes q){return ByteCount(ReplaceByte(q,0,1));}",
            "int main(bytes q){return if(false){Length(Hex(q))}else{7};}",
            "bytes main(bytes q){return if(false){q}else{Retain(q[..])};}",
            "BytesResult main(bytes q){return Attempt(q);}",
            "bytes main(bytes q){return Require(1,q);}",
            "bytes main(bytes q){return Recover(Require(0,q),q);}",
            "int main(bytes q){return ByteCount(ConcatBytes(q,q));}",
        })
        {
            var rejected = Compile(source);
            Reject(() => FrozenReader.Create(rejected, table.Index));
        }

        const int cap = 1 << 20;
        var bytes = new byte[4 * cap + 1];
        bytes[cap] = 42;
        var large = Table(bytes, (0, bytes.Length, raw));
        var retain = Bind(Compile(fields + "bytes main(Q q){return Retain(q.data[q.i..q.j]);}"), large);
        var attempted = Bind(Compile(fields + "BytesResult main(Q q){return Attempt(Retain(q.data[q.i..q.j]));}"), large);
        Check(attempted.Run([0, cap + 1]) is PublishedResult { Error: 5, Value: null } &&
            attempted.RunChecked([0, cap + 1]) is PublishedResult { Error: 5, Value: null }, "Retain failure");
        Check(attempted.Run([cap, cap + 1]) is PublishedResult { Error: 0, Value: byte[] and [42] }, "Retain success");
        var count = Bind(Compile("int main(bytes q){return ByteCount(q);}"), large);
        Check((int)count.Run() == bytes.Length && (int)count.RunChecked() == bytes.Length, "large table count");
        Reject(() => ScalarRunner.RunChecked(Compile("int main(bytes q){return ByteCount(q);}"), bytes), "1048576");
        foreach (bool guided in new[] { false, true })
        {
            var copy = (byte[])RunMode(retain, guided, 1, cap + 1);
            Check(copy.Length == cap && copy[^1] == 42, "bounded retained result");
            copy[^1] = 0;
            Check(RunMode(retain, guided, cap, cap + 1) is byte[] and [42], "fresh snapshot");
            Reject(() => RunMode(retain, guided, 0, cap + 1), "1048576");
        }
        var stop = new CancellationToken(true);
        try { select.Run([0, true, 0], stop); throw new Exception("Missing cancellation"); }
        catch (OperationCanceledException) { checks++; }
        Parallel.For(0, 1024, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            if ((int)RunMode(select, i % 2 == 0, i, true, 0) != (i == 0 ? 11 : 33)) throw new Exception("frame alias");
        });
        return checks;
    }
}
