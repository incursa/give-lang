// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

internal static class SourceChecks
{
    private const string Decl = "private const FrozenBytes T = FreezePages(4, Page);";
    private const string Page = "private bytes Page(int index) { return Byte(index); }";
    private const string Read = "public int main(int n) { return T[n]; }";
    private static string Source(string main = Read, string decl = Decl, string page = Page) =>
        $"namespace Test;\n{decl}\n{page}\n{main}\n";
    private static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new(source, "Table.gv"));

    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        (GiveFrozenResult Result, FrozenRunner Runner) Compile(string source, GiveConstantLimits? limits = null)
        {
            using var file = new MemoryStream();
            var tree = Parse(source);
            var result = DataCompiler.FreezeGive(tree, file, limits);
            if (!result.Diagnostics.IsEmpty) throw new Exception(source + " " + string.Join(" ", result.Diagnostics));
            var reader = result.Reader!;
            var index = result.Index!;
            var editor = DataCompiler.FreezeGive(tree, Stream.Null, limits);
            Check(editor.Reader?.Pin == reader.Pin && editor.Index?.Pin == index.Pin, "diagnostic replay");
            Check(result.Binding.Plan().Scalar == null, "escaped binding");
            Check(!reader.Plan.Write().Contains("Page", StringComparison.Ordinal), "surviving build helper");
            file.Position = 0;
            var table = FrozenTable.Load(file, index.Pin, new());
            return (result, new(reader, table, reader.Pin));
        }
        void Reject(string source, string expected, string contains = "", GiveConstantLimits? limits = null,
            FrozenTableLimits? policy = null)
        {
            using var file = new MemoryStream();
            var result = DataCompiler.FreezeGive(Parse(source), file, limits, policy);
            Check(result.Reader == null && result.Index == null && file.Length == 0 &&
                result.Diagnostics.Any(d => d.Code == expected && d.Message.Contains(contains, StringComparison.Ordinal)) &&
                !result.Diagnostics.Any(d => d.Message.Contains("FrozenPageCount", StringComparison.Ordinal)),
                source + " " + string.Join(" ", result.Diagnostics));
        }
        static string Observed(Func<object> operation)
        {
            try { return operation().ToString()!; }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } reason) { return reason.ToString(); }
        }
        void Both(FrozenRunner runner, int input, string expected)
        {
            Check(Observed(() => runner.RunChecked([input])) == expected, $"checked at {input}");
            Check(Observed(() => runner.Run([input])) == expected, $"guided at {input}");
        }

        var reference = Compile(Source(), new(Iterations:4, OutputBytes:8));
        string pin = reference.Result.Reader!.Pin;
        Check(reference.Result.Binding.Constants.Values.Single() is { Number:null, Kind:TextKind.Bytes, ByteLength:4 },
            "count leaked into summary");
        foreach (string form in new[] { "(FreezePages(4, (Page)))", "FreezePages(((4)), Page)",
            "FreezePages(2 + 2, ((Page)))", "FreezePages(CountPages(), Page)" })
        {
            var c = Compile(Source(decl:Decl.Replace("FreezePages(4, Page)", form) +
                "\nprivate int CountPages(){return 4;}"));
            Check(c.Result.Reader!.Pin == pin, "grouped expression changed result");
        }
        var named = Compile(Source(decl:"private const int FrozenPageCount0=4;\n" +
            Decl.Replace("(4,", "(FrozenPageCount0,")));
        Check(named.Result.Reader!.Pin == pin, "generated name collision");
        const string both = "public int main(int n){return T[n]+U[n];}";
        const string alias = Decl + " private const FrozenBytes U=FreezePages(4, Page);";
        var shared = Compile(Source(both, alias), new(Iterations:4, OutputBytes:12));
        Check(shared.Result.Index is { BlobCount:1, BindingCount:2, StoredBytes:4, ReferencedBytes:8 }, "shared identity");
        Both(shared.Runner, 3, "6");
        var distinct = Compile(Source(both, alias.Replace("U=FreezePages(4, Page)", "U=FreezePages(4, Other)"),
            Page + " private bytes Other(int i){return Byte(i);}"), new(Iterations:8, OutputBytes:16));
        Check(shared.Result.Reader!.Pin == distinct.Result.Reader!.Pin, "equal bytes changed reader");
        var changed = Compile(Source(page:Page.Replace("Byte(index)", "Byte(index+1)")));
        Check(changed.Result.Reader!.Pin != pin, "changed payload retained old pin");
        Both(changed.Runner, 2, "3");
        Both(reference.Runner, 2, "2");
        Both(reference.Runner, 4, "Bounds");
        Both(Compile(Source("public int main(int n){return ByteAt(T,n);}")).Runner, -1, "InvalidValue");
        var empty = Compile(Source("public int main(int n){return ByteCount(T);}",
            Decl.Replace("(4,", "(0,"), Page.Replace("Byte(index)", "Byte(1/0)")), new(Iterations:0));
        Both(empty.Runner, 0, "0");
        var many = Compile(Source("public int main(int index, bool end){return if(end){T[^1]}else{T[index]};}"));
        Check((int)many.Runner.Run([-1, true]) == 3 && (int)many.Runner.RunChecked([1, false]) == 1,
            "argument order or demand");

        foreach (string access in new[] { "T[x]", "alias[x]", "At(x)", "get(x)", "if(x==1){T[77]}else{T[x]}" })
        {
            var loop = Compile(Source($$"""
                private int At(int x){return T[x];}
                public int main(int stop) {
                    var sum=0;
                    var alias=T;
                    var get = (int j)=>T[j];
                    foreach (var x in T) {
                        if(x==stop){break;}
                        if(x==1){continue;}
                        sum=sum+{{access}};
                    }
                    return sum;
                }
                """));
            foreach (var (stop, total) in new[] { (0, "0"), (1, "0"), (3, "2"), (-1, "5") })
                Both(loop.Runner, stop, total);
            int visits = 0;
            Check((int)loop.Runner.RunChecked([0], iterations:new(1, e =>
            {
                if (e.Phase == IterationPhase.Visit) visits++;
            })) == 0 && visits == 1, "extra visit");
        }
        var guarded = Compile(Source("public int main(int stop){var sum=0;foreach(var x in T){" +
            "if(x==stop){break;}sum=sum+T[x-1];}return sum;}"));
        Both(guarded.Runner, 0, "0");
        Both(guarded.Runner, 1, "Bounds");
        Reject(Source(), "GV2080", "--const-iterations", new(Iterations:3));
        Reject(Source(), "GV2080", "--const-output", new(OutputBytes:7));
        Reject(Source(), "GV2080", "--const-slots", new(Slots:0));
        Reject(Source(), "GV2080", "--const-bytes", new(DataBytes:0));
        // Neither empty producers nor a failing first page may bypass or
        // obscure a policy that is invalid before generation starts.
        foreach (var policy in new FrozenTableLimits[] { new(BuildBytes:-1), new(BlobBytes:-1),
            new(Blobs:-1), new(Bindings:-1), new(ReferencedBytes:-1), new(StoredBytes:-1) })
            foreach (var declaration in new[] { Decl, Decl.Replace("(4,", "(0,") })
            {
                try { DataCompiler.FreezeGive(Parse(Source(decl:declaration)), Stream.Null, tableLimits:policy);
                    throw new Exception("negative freeze policy accepted"); }
                catch (ArgumentOutOfRangeException) { checks++; }
            }
        string firstFault = Source(page:Page.Replace("Byte(index)", "Byte(1/index)"));
        Reject(firstFault, "GV2080", "Bindings", policy:new(Bindings:0));
        Reject(firstFault, "GV2080", "Blobs", policy:new(Blobs:0));
        Reject(Source(decl:Decl.Replace("(4,", "(1/0,")), "GV2080", "Bindings", policy:new(Bindings:0));
        Reject(Source(both, alias), "GV2080", "Bindings", policy:new(Bindings:1));
        Reject(Source(), "GV2080", "BlobBytes", policy:new(BlobBytes:3));
        Reject(Source(), "GV2080", "BuildBytes", policy:new(BuildBytes:3));
        Reject(Source(both, alias), "GV2080", "ReferencedBytes", policy:new(ReferencedBytes:7));
        Reject(Source(decl:Decl.Replace("(4,", "(-1,")), "GV2015", "nonnegative");
        Reject(Source(decl:Decl.Replace("(4,", "(1/0,")), "GV2015", "'T'");
        Reject(Source(page:Page.Replace("int index", "long index").Replace("Byte(index)", "Byte(0)")), "GV2081", "signature");
        Reject(Source("public int main(int n){return 1;}", page:Page.Replace("Byte(index)", "Byte(1/(1-index))")),
            "GV2015", "page 1");
        Reject(Source(page:Page.Replace("return", "var hidden = (int j)=>T[j];return")), "GV2081", "while building");
        Reject(Source(page:Page.Replace("Byte(index)", "if(true){Byte(index)}else{T}")), "GV2081", "while building");
        Reject(Source(decl:Decl + " private const int Hidden = ByteCount(T);"), "GV2081", "while building");
        Reject(Source("public bytes main(int n){return T;}"), "GV2081", "cannot escape");
        Reject(Source("public int main(int n){return if(n==7){Length(Hex(T))}else{0};}"), "GV2081", "Hex");
        Reject(Source(decl:Decl.Replace("private", "public")), "GV2081", "private");
        const string legacy = "namespace Existing; record FrozenBytes { int number; } private const FrozenBytes X = FrozenBytes(7);" +
            "public int main(){return X.number;}";
        Check(!DataCompiler.IsFrozenSource(Parse(legacy)) && DataCompiler.BindGive(Parse(legacy)).Diagnostics.IsEmpty,
            "ordinary record was captured");
        Reject(legacy, "GV2081", "already declared");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { DataCompiler.FreezeGive(Parse(Source()), Stream.Null, cancellation:cancellation.Token); throw new Exception("cancel"); }
        catch (OperationCanceledException) { checks++; }
        return checks;
    }
}
