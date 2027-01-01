// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Monad.Compiler;
using Monad.MapExecution;

internal static class ScopedModuleChecks
{
    public static void Test()
    {
        const string values = """
            namespace Store.Time;
            public record Stamp { long tick; requires Positive; }
            private bool Positive(long tick) { return tick > 0; }
            """;
        const string lib = """
            namespace Store.Time;
            public record Window {
                Stamp start; Stamp end;
                requires Ordered;
                operation long Size() { return self.end.tick - self.start.tick; }
            }
            private bool Ordered(Stamp start, Stamp end) { return start.tick <= end.tick; }
            private const int One = 1;
            public Window Open(long n) { return Window(Stamp(One), Stamp(n)); }
            """;
        const string header = "namespace Client; import Store.Time; ";
        static void Check(bool ok) { if (!ok) throw new Exception("Scoped module mismatch."); }
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static void Reject(Action test)
        {
            try { test(); } catch (InvalidDataException) { return; }
            throw new Exception("Expected a scoped module rejection.");
        }
        var scopedEdit = SyntaxTree.ParseGiveText(new(values, "Open.gv"));
        Check(scopedEdit.Diagnostics.IsEmpty && scopedEdit.ToFullString() == values &&
            scopedEdit.Root.Types.Single().Name.Text == "Stamp" && scopedEdit.Root.Functions.Length == 1);
        var moved = scopedEdit.WithChanges([new(new(0, 0), "// moved\n")]);
        Check(moved.Diagnostics.IsEmpty && moved.Root.Types[0].Name.Span.Start == scopedEdit.Root.Types[0].Name.Span.Start + 9);
        Check(DataCompiler.AnalyzeLibrary(moved, ["Positive"]).Diagnostics is [{ Code: "GV4012" }]);
        var standalone = DataCompiler.BindGive(SyntaxTree.ParseText("""
            namespace Orders;
            private const int Fee = 2;
            public int main(int n) { return n + Fee; }
            """)).Plan();
        Check(ScalarRunner.Run(standalone.Scalar!, 40) is 42);
        foreach (string invalid in new[]
        {
            values, header + "public int main(){return 1;}", "namespace Client; int main(){return 2;}",
            "namespace Client; read int Read(); public int main(){return Read();}"
        }) Check(SourceProfile.Analyze(SyntaxTree.ParseText(invalid), "give").Diagnostics is [{ Code: "GV4012" }]);
        Check(DataCompiler.BindGive(SyntaxTree.ParseText("namespace Client public int main(){return 1;}"))
            .Diagnostics is [{ Code: "GV4001", Span.Start: 17 }]);
        Check(DataCompiler.BindGive(SyntaxTree.ParseText("namespace Client; public int main(){return true;}"))
            .Diagnostics is [{ Code: not "GV4012" }]);
        var bytes = GiveModule.Create("Store.Time", [new(lib, "a.gv"), new(values, "b.gv")]).Write();
        var module = GiveModule.Read(bytes, Pin(bytes));
        Check(bytes.SequenceEqual(GiveModule.Create("Store.Time", [new(values, "moved/c.gv"), new(lib)]).Write()));
        var doc = JsonNode.Parse(bytes)!;
        Check(doc["schema"]!.ToString() == "give.module.v4" && doc["exports"]!.AsArray().Count == 1);
        doc["exports"]![0]!["name"] = "Ordered";
        var forged = System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString());
        Reject(() => GiveModule.Read(forged, Pin(forged)));
        GiveBinding Bind(string body) => module.Link(SyntaxTree.ParseText(header + body));
        var program = Bind("""
            record Box { long tick; operation long Size() { return self.tick; } }
            bool Positive(long n) { return true; }
            public long main(long n) { return Open(n).Size() + Box(2).Size(); }
            """).Plan();
        var plan = program.Scalar ?? throw new Exception(string.Join(", ", program.Diagnostics));
        Check(ScalarRunner.Run(plan, 41L) is 42L && ScalarRunner.RunChecked(plan, 41L) is 42L);
        foreach (long n in new[] { 0L, -1L })
        {
            try { ScalarRunner.Run(plan, n); throw new Exception("Invalid Stamp accepted."); }
            catch (ContractException) { }
        }
        foreach (var body in new[] {
            "public bool main(){return Positive(5);}", "public int main(){return One;}",
            "public long main(){return Window(Stamp(1),2).Size();}",
            "public long main(){return Size(Open(2));}", "public long main(){return Open(2).Missing();}",
            "record Same{long tick;}public long main(){return Window(Same(1),Stamp(2)).Size();}"
        }) Check(!Bind(body).Diagnostics.IsEmpty);
        Reject(() => Bind("record Stamp{long tick;}public int main(){return 1;}"));
        Reject(() => module.Link(SyntaxTree.ParseText("namespace Client; public long main(){return 1;}")));
        Reject(() => GiveModule.Create("Bad", [new("namespace Bad; record Local{int x;} public Local Leak(){return Local(1);}")]));
        Reject(() => GiveModule.Create("Bad", [new("namespace Bad; public record Leak{Local x;} record Local{int n;}")]));
        var other = GiveModule.Create("Other", [new("namespace Other; public record Stamp{long tick;}")]);
        Reject(() => GiveModule.Link(SyntaxTree.ParseText(header + "import Other; public int main(){return 0;}"), [other, module]));
        DirectImportSites();
        Console.WriteLine("PASS scoped module visibility, record operations, validators, nominal types, stable moves and tampering");
    }

    private static void DirectImportSites()
    {
        static InvalidDataException Failure(Action bind)
        {
            try { bind(); } catch (InvalidDataException error) { return error; }
            throw new Exception("Expected a rejected link.");
        }
        const string name = "Store  . // 📐\r\n   Length";
        const string start = "namespace Bench; // 📐 import Store.Length;\r\nimport   ";
        const string body = "public int main(int n) { return n; }";
        var file = new SourceText(start + name + "  ; " + body, "Caller/Main.gv");
        var tree = SyntaxTree.ParseGiveText(file);
        var library = GiveModule.Create(new SourceText(
            "namespace Store.Volume; public int Value(int n) { return n; }", "Library/Main.gv"));
        foreach (var failure in new[] { Failure(() => library.Link(tree)), Failure(() => library.LinkForReplay(tree)) })
        {
            if (failure.InnerException is not GiveSourceError error || error.File != file ||
                error.Issue.Code != "GV4001" || error.Issue.Span != new TextSpan(start.Length, name.Length) ||
                !error.Message.Contains("Store.Length") || !error.Message.Contains("Store.Volume"))
                throw new Exception("Expected the exact direct import, including internal trivia.", failure);
        }

        var bridge = GiveModule.CreateWithImports("Bridge", [new SourceText(
            "namespace Bridge; import Store.Volume; public int Forward(int n) { return Value(n); }")], [library], new());
        var usesBridge = SyntaxTree.ParseGiveText(new SourceText("namespace Bench; import Bridge; " + body));
        var missing = Failure(() => GiveModule.Link(usesBridge, [bridge]));
        if (!missing.Message.Contains("Missing pinned module 'Store.Volume'") ||
            missing.InnerException is GiveSourceError ||
            Failure(() => library.Link(SyntaxTree.ParseGiveText(new SourceText("namespace Bench; " + body))))
                .InnerException is GiveSourceError ||
            Failure(() => GiveModule.Link(tree, [library, library])).InnerException is GiveSourceError)
            throw new Exception("Do not guess a caller site for unmatched dependencies.");
    }
}
