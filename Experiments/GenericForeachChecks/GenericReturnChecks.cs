// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericReturnChecks
{
    public static void Run()
    {
        const string type = "record Series<E>{E[] values;}";
        const string loop = " Collect<T>(T[] xs,T seed){T[] copy=T[]();foreach(T x in xs){copy=Append(copy,x);}";
        const string fold = loop + "return ";
        const string record = " Collect<T>(T[] xs,T seed){Series<T> copy=Series<T>(T[]());" +
            "foreach(T x in xs){copy=Series<T>(Append(copy.values,x));}return ";
        const string two = "Collect<int>(Append(Append(int[](),n),n+3),-1)";
        const string empty = "Collect<int>(int[](),-1)";
        const string row = "private record Row{int a;int b;}";
        const string rows = "Collect<Row>(Append(Append(Row[](),Row(n,1)),Row(n+1,2)),Row(0,0))";
        const string shadow = """
            private record T{int n;}
            private record E{int n;}
            private int x(int n){return n;}
            private int xs(int n){return n;}
            private int seed(int n){return n;}
            private int values(int n){return n;}
            private int copy(int n){return n;}
            private int alias(int n){return n;}
            """;
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
            checks++;
        }

        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static string Schema(byte[] bytes)
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.GetProperty("schema").GetString()!;
        }
        static SourceText Library(string helper) => new("namespace Lists;public " + type + "public " + helper, "Lists.gv");
        static SourceText Local(string helper, string main) => new("namespace App;private " + type + "private " + helper + main, "Local.gv");

        void Test(string helper, string expression, int? expected, int visits, string declarations = "")
        {
            var main = declarations + $"public int main(int n){{return {expression};}}";
            var library = Library(helper);
            var client = new SourceText("namespace App;import Lists;" + shadow + main, "Client.gv");
            var wire = GiveModule.Create("Lists", [library]).Write();
            Check(Schema(wire) == "give.module.v25", "Unmarked return expression: " + helper);
            var pin = GiveModule.Read(wire, Pin(wire));
            Check(pin.Write().SequenceEqual(wire), "Template replay changed bytes.");
            Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(Local(helper, main))));
            Scalar(pin.Link(SyntaxTree.ParseGiveText(client)));
            Package(new GivePackage([library, client]));
            Package(new GivePackage([client], modules: [pin]));

            void Scalar(GiveBinding binding)
            {
                var analysis = binding.Plan();
                var scalar = analysis.Scalar ?? throw new Exception(helper + "\n" + string.Join("\n", analysis.Diagnostics));
                var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
                Probe(o => ScalarRunner.RunChecked(plan, 9, default, o));
                Probe(o => ScalarRunner.Run(plan, 9, default, o));
            }
            void Package(GivePackage package)
            {
                var model = EntryPackage.Read(package.Model.Write());
                var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"], (_, _) => throw new Exception("Host call."));
                Probe(o => runner.RunChecked([9], default, o));
                Probe(o => runner.Run([9], default, o));
            }
            void Probe(Func<IterationOptions, object> run)
            {
                int seen = 0;
                object? result;
                try { result = run(new(visits, e => { if (e.Phase == IterationPhase.Visit) seen++; })); }
                catch (ArgumentOutOfRangeException) when (expected == null) { result = null; }
                Check(Equals(result, expected) && seen == visits, $"{helper} {expression} produced {result} after {seen} visits.");
                if (visits == 0) return;
                try { run(new(visits - 1)); throw new Exception("No visit ceiling: " + helper); }
                catch (IterationLimitException e) when (e.Limit == visits - 1) { checks++; }
            }
        }

        const string wrapped = "Series<T>" + fold + "Series<T>(copy);}";
        Test(wrapped, two + ".values[1]", 12, 2);
        Test(wrapped, rows + ".values[0].a+" + two + ".values[1]", 21, 4, row);
        Test("T[]" + fold + "(copy);}", two + "[0]", 9, 2);
        Test("T" + fold + "copy[0];}", empty, null, 0);
        Test("T" + fold + "copy[^1];}", rows + ".b", 2, 2, row);
        Test("T" + fold + "copy[2];}", two, null, 2);
        Test("int" + fold + "Count(copy);}", empty, 0, 0);
        Test("int" + fold + "Count(copy)+Count(copy);}", two, 4, 2);
        Test("T[]" + record + "copy.values;}", two + "[1]", 12, 2);
        Test("T" + record + "copy.values[0];}", rows + ".a", 9, 2, row);
        Test("int" + record + "Count(copy.values);}", two, 2, 2);
        Test(wrapped.Replace("T[] copy", "var alias=xs;T[] copy").Replace("in xs", "in alias"),
            rows + ".values[1].b", 2, 2, row);
        Test(wrapped.Replace("foreach", "T[] alias=xs;foreach").Replace("in xs", "in alias"),
            two + ".values[0]", 9, 2);

        // The result may demand the accumulator in a condition, an arm, or
        // both. Reading it twice shares work. A skipped arm has no visits.
        const string guarded = "T" + fold + "if(Count(copy)>0){copy[0]}else{seed};}";
        Test(guarded, empty, -1, 0);
        Test(guarded, two, 9, 2);
        Test("T" + fold + "if(1<0){copy[99]}else{seed};}", two, -1, 0);
        Test("T" + fold + "if(1<0){seed}else{copy[0]};}", two, 9, 2);
        Test("T" + fold + "if(Count(copy)>0){seed}else{seed};}", two, -1, 2);

        const string terminal = "T" + loop + "if(Count(copy)>0){return copy[0];}else{return seed;}}";
        Test(terminal, two, 9, 2);
        Test(terminal, empty, -1, 0);
        Test(terminal.Replace("return seed;", "var later=seed;return later;"), empty, -1, 0);
        Test(terminal.Replace("Count(copy)>0", "1<0"), two, -1, 0);
        Test(terminal.Replace("Count(copy)>0", "1<0").Replace("return seed;", "return copy[1];"), two, 12, 2);
        Test(terminal.Replace("copy[0]", "copy[^1]"), rows + ".b", 2, 2, row);
        Test("int" + loop + "if(Count(copy)>0){return Count(copy);}else{return 0;}}", two, 2, 2);

        Test(terminal.Replace("return seed;", "if(1<0){return copy[99];}else{return seed;}"), empty, -1, 0);
        const string comparison = "int" + fold + "if(Count(copy)>0){Count(copy)}else{0};}";
        Test(comparison.Replace("foreach", "var alias=xs;foreach").Replace("in xs", "in alias")
            .Replace("Count(copy)>0", "Count(copy)==Count(alias)"), two, 2, 2);
        Test("T" + fold + "Series<T>(copy).values[0];}", rows + ".a", 9, 2, row);

        void Reject(Action attempt, string reason)
        {
            try { attempt(); }
            catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Expected rejection " + reason);
        }

        // These helpers are never called. An error in an unselected arm or
        // another lexical scope must still prevent publication of a pin.
        void Invalid(string helper, string code = "GV2082", string? culprit = null)
        {
            var file = Local(helper, "public int main(int n){return n;}");
            var syntax = SyntaxTree.ParseGiveText(file);
            Check(syntax.Diagnostics.IsEmpty, "Unexpected syntax error in " + helper);
            var binding = DataCompiler.BindGive(syntax);
            Check(binding.Diagnostics.Any(d => d.Code == code && (culprit == null ||
                file.Text.Substring(d.Span.Start, d.Span.Length) == culprit)),
                $"Expected {code} at {culprit} in {helper}, got {string.Join(" ", binding.Diagnostics)}");
            Reject(() => new GivePackage([file]), code);
            Reject(() => GiveModule.Create("Lists", [Library(helper)]), code);
        }
        Invalid("T" + fold + "seed;}");
        Invalid("T" + fold + "(seed);}");
        Invalid("T[]" + fold + "xs;}");
        Invalid("T" + fold + "xs[0];}");
        Invalid("int" + fold + "Count(xs);}");
        Invalid("T" + fold + "Count(copy);}");
        Invalid("T" + fold + "copy;}");
        Invalid("T[]" + fold + "copy[0];}");
        Invalid("T" + fold + "copy[x];}", culprit: "x");
        Invalid("T" + fold + "copy[later];}", culprit: "later");
        Invalid("T" + fold + "copy.values;}");
        Invalid("T[]" + record + "copy.missing;}", culprit: "missing");
        Invalid("T" + record + "copy.values;}");
        Invalid("T" + fold + "Hidden(copy);}", culprit: "Hidden");
        Invalid("T" + fold + "Collect<T>(copy,seed);}", "GV2083");
        Invalid("T" + fold + "if(1<0){x}else{copy[0]};}");
        Invalid("T" + fold + "if(1<0){0}else{copy[0]};}");
        Invalid("T" + fold + "if(1<0){notDeclared}else{copy[0]};}", culprit: "notDeclared");
        Invalid(terminal.Replace("return seed;", "return x;"));
        Invalid(terminal.Replace("return seed;", "return 0;"));
        Invalid(terminal.Replace("return seed;", "return later;"), culprit: "later");
        Invalid(terminal.Replace("return seed;", "var later=xs;return later;"), culprit: "later");
        Invalid(terminal.Replace("Count(copy)>0", "1<0").Replace("copy[0]", "seed"));
        Invalid(wrapped.Replace("Series<T>(copy)", "Series<T>(copy[0])"));
        Invalid(wrapped.Replace("Series<T>(copy)", "Series<int>(copy)"));
        Invalid(wrapped.Replace("Series<T>(copy)", "Series<T>(Append(copy,x))"));
        Invalid(wrapped.Replace("T[] copy", "var alias=xs;T[] copy").Replace("in xs", "in alias")
            .Replace("Series<T>(copy)", "Series<T>(alias)"));

        // The prior v23/v24 pins were generated with the bare return on
        // the compiler immediately before expression returns were added.
        const string bare = "T[]" + fold + "copy;}";
        const string use = "public int Keep(int n){return Collect<int>(Append(int[](),Next(n)),0)[0];}";
        var dep = GiveModule.Create("Base", [new SourceText("namespace Base;public int Next(int n){return n+1;}", "Base.gv")]);
        static byte[] Standalone(string template) => GiveModule.Create("Plain", [
            new SourceText("namespace Plain;public " + template, "Plain.gv")]).Write();
        byte[] Via(string template) => GiveModule.CreateWithImports("Via", [
            new SourceText("namespace Via;import Base;private " + template + use, "Via.gv")], [dep], new()).Write();
        var old = Standalone(bare);
        var previous = Via(bare);
        Check(Schema(old) == "give.module.v23" &&
            Pin(old) == "7b1791c96b18de3a759314232db9c9937bdf88a0e8549455e4981e766d23e8aa", "Changed v23 return.");
        Check(Schema(previous) == "give.module.v24" &&
            Pin(previous) == "978d7cc4847242895eec2850151b3b61068b458a51fe94ed98bba9b5baaeef78", "Changed v24 return.");
        const string grouped = "T[]" + fold + "(copy);}";
        var current = Standalone(grouped);
        var updated = Via(grouped);
        var basis = dep.Write();
        Check(Schema(current) == "give.module.v25" && Schema(updated) == "give.module.v26", "Missing return gate.");
        static byte[] Retag(byte[] source, string tag) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(source).Replace(Schema(source), tag, StringComparison.Ordinal));
        foreach (var (source, tag) in new[] { (current, Schema(old)), (old, Schema(current)) })
        {
            var forged = Retag(source, tag);
            Reject(() => GiveModule.Read(forged, Pin(forged)), "GV2124");
        }
        foreach (var (source, tag) in new[] { (updated, Schema(previous)), (previous, Schema(updated)) })
        {
            var forged = Retag(source, tag);
            Reject(() => GiveModule.ReadMany([(forged, Pin(forged)), (basis, Pin(basis))], new()), "GV2124");
        }

        // Only Wrap imports the templates. The caller cannot address either
        // the constructor or the helper through that edge.
        var hidden = GiveModule.Create("Lists", [Library(wrapped)]);
        var wrapper = GiveModule.CreateWithImports("Wrap", [new SourceText(
            "namespace Wrap;import Lists;public int ReadBack(int n){return " + two + ".values[1];}", "Wrap.gv")], [hidden], new());
        var lib = hidden.Write();
        var wrap = wrapper.Write();
        var pins = GiveModule.ReadMany([(wrap, Pin(wrap)), (lib, Pin(lib))], new());
        var tree = SyntaxTree.ParseGiveText(new SourceText("namespace Client;import Wrap;" + shadow +
            "private int Collect(int n){return n;}private record Series{int x;}" +
            "public int main(int n){return Collect(ReadBack(n));}", "Client.gv"));
        Check(ScalarRunner.RunChecked(GiveModule.Link(tree, pins).Plan().Scalar!, 9) is 12, "Hidden return captured.");
        foreach (string bad in new[] { two + ".values[0]", "Series<int>(int[]()).values[0]" })
        {
            var attempt = SyntaxTree.ParseGiveText(new SourceText(
                "namespace Client;import Wrap;public int main(int n){return " + bad + ";}", "Client.gv"));
            try { Check(!GiveModule.Link(attempt, pins).Diagnostics.IsEmpty, "Exposed hidden return: " + bad); }
            catch (InvalidDataException e) when (e.InnerException is GiveSourceError) { checks++; }
        }
        Console.WriteLine($"PASS {checks} generic foreach returns");
    }
}
