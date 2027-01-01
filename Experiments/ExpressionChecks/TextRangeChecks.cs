// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TextRangeChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("Text range: " + label);
    }

    private static void Reject(Action use, string label)
    {
        try { use(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Accepted " + label);
    }

    private static (ScalarPlan Scalar, EntryPackage Package) Compile(string signature, string extra = "")
    {
        var source = new SourceText("namespace Strings; public " + signature + extra, "Strings.gv");
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
        if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
            throw new Exception(signature + "\n" + string.Join("\n", analysis.Diagnostics));
        var bytes = Encoding.UTF8.GetBytes(analysis.Scalar.Write());
        var scalar = ScalarPlan.Read(bytes);
        var data = new GivePackage([source]).Model.Write();
        var package = EntryPackage.Read(data);
        Check(Encoding.UTF8.GetBytes(scalar.Write()).SequenceEqual(bytes) &&
            package.Write().SequenceEqual(data), "canonical reload");
        return (scalar, package);
    }

    private static Action<object, object> Probe(string signature, string extra = "")
    {
        var (scalar, package) = Compile(signature, extra);
        var runner = new EntryRunner(package.Link(["Strings.main"], [])["Strings.main"],
            (_, _) => throw new Exception("Unexpected host"));
        return (input, expected) =>
        {
            Match(() => ScalarRunner.Run(scalar, input));
            Match(() => ScalarRunner.RunChecked(scalar, input));
            Match(() => runner.Run([input]));
            Match(() => runner.RunChecked([input]));
            void Match(Func<object> evaluate)
            {
                object value;
                try { value = evaluate(); }
                catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { value = fault; }
                Check(value.Equals(expected), $"{signature} with {input} expected {expected}, got {value}");
            }
        };
    }

    public static void Run()
    {
        // Use explicit scalar fragments for the oracle. A combining mark, a
        // zero-width joiner, a supplementary code point and a NUL each count once.
        string[] pieces = ["x", "🎸", "e", "\u0301", "\0", "\r", "\n", "\u200D", "\U0010FFFF"];
        string sample = string.Concat(pieces);
        var values = new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, int.MaxValue };
        int pairs = 0;
        foreach (bool startBack in new[] { false, true })
        foreach (bool endBack in new[] { false, true })
        {
            var expression = "s[" + (startBack ? "^" : "") + "a.." + (endBack ? "^" : "") + "b]";
            var sources = new GivePackage([new(
                "namespace Strings; public string Part(string s,int a,int b){return " + expression + ";}", "Strings.gv")]);
            var model = EntryPackage.Read(sources.Model.Write());
            var runner = new EntryRunner(model.Link(["Strings.Part"], [])["Strings.Part"],
                (_, _) => throw new Exception("Unexpected host"));
            foreach (int a in values)
            foreach (int b in values)
            {
                long first = startBack ? pieces.Length - (long)a : a;
                long last = endBack ? pieces.Length - (long)b : b;
                object expected = first >= 0 && last >= first && last <= pieces.Length
                    ? string.Concat(pieces[(int)first..(int)last]) : ScalarFailure.Bounds;
                foreach (bool guided in new[] { false, true })
                {
                    object result;
                    try { result = guided ? runner.Run([sample, a, b]) : runner.RunChecked([sample, a, b]); }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } fault) { result = fault; }
                    Check(expected.Equals(result), $"{expression} with {a}, {b} gave {result}, expected {expected}");
                }
                pairs++;
            }
        }
        var all = Probe("text main(string s){return s[..];}");
        all("", "");
        all(sample, sample);
        Probe("string main(string s){return s[1..][..^1];}")(sample, string.Concat(pieces[1..^1]));
        Probe("string main(string s){return s[^0..];}")(sample, "");
        Probe("char main(string s){return s[..^1][1];}")(sample, new Rune(0x1f3b8));
        Probe("int main(string s){var k=0;foreach(char c in s[1..^1]){k++;}return k;}")(sample, 7);
        Probe("string main(string s){var f=(string t)=>t[1..^1];return f(s);}")(sample, string.Concat(pieces[1..^1]));
        var choose = Probe("string main(int n){return if(n==0){\"\"}else{\"a🎸\"[^n..]};}");
        choose(0, "");
        choose(1, "🎸");
        choose(int.MinValue, ScalarFailure.Bounds);
        var fail = Probe("text main(int n){return \"a\"[-1..(4/n)];}");
        fail(1, ScalarFailure.Bounds);
        fail(0, ScalarFailure.DivisionByZero);
        Probe("text main(int n){return \"a\"[..(n+1)];}")(int.MaxValue, ScalarFailure.Overflow);
        Probe("text main(int n){return Lit;}", " const string Lit=\"a🎸b\"[1..^1];")(0, "🎸");
        Probe("text main(int n){return Lit;}",
            " const string Lit=Part(\"a🎸b\"); private string Part(string s){return s[1..^1];}")(0, "🎸");
        Wire();
        Reads();
        Console.WriteLine($"PASS {pairs} signed Unicode range pairs per runner, scalar reload, demand, constants and wire versions");
    }

    private static void Wire()
    {
        var (scalar, package) = Compile("string main(string s){return s[1..2];}");
        Check(scalar.Version == ScalarPlan.TextRangeSchema && package.Version == EntryPackage.TextRangeSchema, "versions");
        Check(!scalar.Body.Steps.Any(s => s.Activity.Name == "CodePointCount"), "redundant length scan");
        var part = ScalarComposition.Create([new("Lib.Trim", scalar)], [new("App.Crop", ["Lib.Trim"])]);
        Check(part.Version == ScalarComposition.TextRangeSchema &&
              ScalarComposition.Read(Encoding.UTF8.GetBytes(part.Write())).Write() == part.Write(), "composition");
        string raw = PlanDocument.Write([new("main", scalar.Body)]);
        Check(raw.Contains("monad.computation.v7") &&
            PlanDocument.Write(PlanDocument.Read(Encoding.UTF8.GetBytes(raw))) == raw, "computation");
        Reject(() => PlanDocument.ReadGeneric(Encoding.UTF8.GetBytes(raw)), "generic reader of v7");
        string opaque = PlanDocument.WriteGeneric([new("main", scalar.Body)]);
        var generic = PlanDocument.ReadGeneric(Encoding.UTF8.GetBytes(opaque));
        Check(PlanDocument.WriteGeneric(generic) == opaque, "opaque name round trip");
        Reject(() => new ScalarPlan(generic.Single().Plan), "generic operation as checked primitive");
        Reject(() => PlanDocument.Read(Encoding.UTF8.GetBytes(opaque)), "opaque operation in checked plan");
        Reject(() => PlanDocument.Write(generic), "opaque re-emission");
        Reject(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write().Replace(
            ScalarPlan.TextRangeSchema, ScalarPlan.ColumnsSchema))), "old scalar header");
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(package.Write()).Replace(
            EntryPackage.TextRangeSchema, EntryPackage.ColumnsSchema))), "old package header");
        Reject(() => ScalarComposition.Read(Encoding.UTF8.GetBytes(part.Write().Replace(
            ScalarComposition.TextRangeSchema, ScalarComposition.ColumnsSchema))), "old composition header");
        var (normal, original) = Compile("string main(string s){return CodePointRange(s);}",
            " private string CodePointRange(string s){return s;}");
        Check(!normal.UsesTextRanges && !original.UsesTextRanges, "user-defined function name");
    }

    private static void Reads()
    {
        const string code = """
            namespace Strings;
            read string Load(int id);
            read int Bound(int id);
            public string Part(int skip) {
                if(skip == 1){return "dormant";}
                return Load(1)[^Bound(2)..^Bound(3)];
            }
            """;
        var model = EntryPackage.Read(new GivePackage([new(code, "Strings.gv")]).Model.Write());
        var entry = model.Link(["Strings.Part"], [
            new HostBinding(new("host.Strings.Load", ["int"], "text", Effect.Read)),
            new HostBinding(new("host.Strings.Bound", ["int"], "int", Effect.Read))])["Strings.Part"];
        foreach (bool guided in new[] { false, true })
        foreach (int bad in new[] { -1, 0, 1, 2, 3 })
        {
            List<int> seen = [];
            var runner = new EntryRunner(entry, (_, args) =>
            {
                int id = (int)args[0];
                seen.Add(id);
                if (id == bad) throw new IOException("failed " + id);
                return id == 1 ? "a🎸b" : 4 - id;
            });
            object[] input = [bad == -1 ? 1 : 0];
            string answer;
            try { answer = (string)(guided ? runner.Run(input) : runner.RunChecked(input)); }
            catch (IOException e) { answer = e.Message; }
            string expected = bad == -1 ? "dormant" : bad == 0 ? "🎸" : "failed " + bad;
            // The three read effects are independent roots. A failed receipt
            // must not silence the other reads in the demanded branch.
            Check(expected == answer && seen.SequenceEqual(Enumerable.Range(1, bad < 0 ? 0 : 3)),
                $"ordered demand for {bad}, got {answer} after {string.Join(",", seen)}");
        }
    }
}
