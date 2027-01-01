// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.MapExecution;

internal static class PeerInferenceChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            ++checks;
        }
        void Reject(Action action, string? code = null)
        {
            try { action(); }
            catch (InvalidDataException error) when (code == null || error.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Invalid peer call accepted.");
        }
        static SourceText File(string name, string body) => new("namespace Kit;" + body, name + ".gv");
        static SourceText Use(string result, string declarations = "") =>
            File("Use", declarations + "public int Evaluate(int n){return " + result + ";}");
        static SourceText Client(string result, string declarations = "") =>
            new("namespace App;import Kit;" + declarations + "public int main(int n){return " + result + ";}", "App.gv");
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static TextSpan At(SourceText file, string helper) =>
            new(file.Text.LastIndexOf(helper + "(", StringComparison.Ordinal), helper.Length);
        static byte[] Replace(byte[] wire, string from, string to) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wire).Replace(from, to, StringComparison.Ordinal));
        void Retained(GivePackage package, int value)
        {
            var entry = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected provider."));
            Check(runner.RunChecked([7]).Equals(value) && runner.Run([7]).Equals(value), "Wrong retained result.");
        }
        string Scalar(GiveBinding binding, int value)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            Check(ScalarRunner.RunChecked(plan, 7).Equals(value) && ScalarRunner.Run(plan, 7).Equals(value),
                "Wrong scalar result.");
            return plan.Write();
        }

        var app = Client("Evaluate(n)");
        var tree = SyntaxTree.ParseGiveText(app);
        var data = new SourceText("namespace Data;public record Series<E>{E[] values;}", "Data.gv");
        var series = GiveModule.Create("Data", [data]);
        const string identity = "private T Id<T>(T x){return x;}";
        var id = File("Help", identity);
        var call = Use("Id(n)");
        GivePackage Source(SourceText helper, SourceText caller, string name, string actual, int expected,
            GivePackage? previous = null, ImmutableArray<GiveModule> modules = default)
        {
            var cold = new GivePackage([helper, caller, app], modules: modules);
            var warm = new GivePackage([app, caller, helper], previous ?? cold, modules: modules);
            var span = At(caller, name);
            Check(cold.Model.Write().SequenceEqual(warm.Model.Write()), "File order or cache changed the model.");
            foreach (var package in new[] { cold, warm })
            {
                var syntax = package.SourceTree(caller.Path)!;
                Check(syntax.ToFullString() == caller.Text && syntax.Root.DescendantNodes().OfType<InvocationSyntax>()
                    .Any(c => c.Name.Span == span && c.TypeArgument == null), "Physical call was rewritten.");
                Check(package.InferredArgumentAt(caller.Path, span) == actual &&
                    package.InferredArgumentAt(helper.Path, span) == null, "Wrong file or type argument.");
                Check(package.VisibleFrom(caller.Path).Any(d => d.Source.Path == helper.Path &&
                    d.Declaration is FunctionSyntax f && f.Name.Text == name), "Missing peer origin.");
                Retained(package, expected);
            }
            return warm;
        }

        // The explicit module digests were captured on stage38b before peer inference.
        void Compare(SourceText helper, SourceText caller, SourceText annotated, string name, int value,
            string oldDigest, bool imported)
        {
            var source = Source(helper, caller, name, "int", value, modules: imported ? [series] : []);
            Reject(() => new GivePackage(GiveTextMode.LegacyExpansion, [caller, helper, app],
                modules: imported ? [series] : []), "GV2127");
            var original = new GivePackage([helper, annotated, app], modules: imported ? [series] : []);
            Check(source.Model.Write().SequenceEqual(original.Model.Write()), "Changed retained specialization.");
            if (imported)
            {
                var direct = new GivePackage([caller, data, app, helper]);
                Check(direct.InferredArgumentAt(caller.Path, At(caller, name)) == "int", "Missing Series evidence.");
                Retained(direct, value);
            }
            byte[] Pack(params SourceText[] files) => (imported
                ? GiveModule.CreateWithImports("Kit", [.. files], [series], new())
                : GiveModule.Create("Kit", [.. files])).Write();
            ImmutableArray<GiveModule> Open(byte[] wire)
            {
                if (!imported) return [GiveModule.Read(wire, Hash(wire))];
                var dep = series.Write();
                return GiveModule.ReadMany([(wire, Hash(wire)), (dep, Hash(dep))], new());
            }
            var old = Pack(helper, annotated);
            var wire = Pack(helper, caller);
            Check(Hash(old) == oldDigest && Pack(annotated, helper).SequenceEqual(old), "Explicit pin changed.");
            Check(Pack(caller, helper).SequenceEqual(wire), "Inferred pin depends on file order.");
            var oldPins = Open(old);
            var pins = Open(wire);
            var kit = pins.Single(m => m.Name == "Kit");
            Check(kit.UsesInferredCalls && kit.UsesPeerHelpers && kit.Write().SequenceEqual(wire) &&
                oldPins.Single(m => m.Name == "Kit").Write().SequenceEqual(old), "Pin replay changed.");
            var binding = GiveModule.Link(tree, pins);
            Check(Scalar(binding, value) == Scalar(GiveModule.Link(tree, oldPins), value), "Scalar plans differ.");
            var reloaded = new GivePackage([app], modules: pins);
            Retained(reloaded, value);
            Check(reloaded.InferredArgumentAt(caller.Path, At(caller, name)) == null, "Sealed caller visible.");
            string prior = imported ? "give.module.v28" : "give.module.v27";
            string current = imported ? "give.module.v32" : "give.module.v31";
            Reject(() => Open(Replace(wire, current, prior)), "GV2127");
            Reject(() => Open(Replace(old, prior, current)), "GV2127");
        }
        Compare(id, call, Use("Id<int>(n)"), "Id", 7,
            "6b8f8248e8ca8b2efe693f4a3dd62ca34c144126a2513b2680342a739539ac8b", false);
        var size = File("Help", "import Data;private int Size<T>(Series<T> xs){return Count(xs.values);}");
        const string input = "(Series<int>(Append(int[](),n)))";
        Compare(size, Use("Size" + input), Use("Size<int>" + input), "Size", 1,
            "02e38057942b17fc1e1f7553abdb29f17e00434790b5fb865b59f24474ef5daf", true);

        // Equal source offsets in two callers must select different specializations after relocation.
        var other = File("Other", "public int OtherVal(int n){return Id((short)n);}");
        var at = At(call, "Id");
        var dual = new GivePackage([other, call, app, id]);
        Check(At(other, "Id") == at && dual.InferredArgumentAt(call.Path, at) == "int" &&
            dual.InferredArgumentAt(other.Path, at) == "short", "Same-offset callers shared evidence.");
        var both = GiveModule.Create("Kit", [other, id, call]);
        var combined = Client("Evaluate(n)+OtherVal(n)");
        var combinedLink = both.Link(SyntaxTree.ParseGiveText(combined));
        Scalar(combinedLink, 14);
        int firstOffset = combined.Text.Length + 1 + id.Text.Length + 1 + at.Start;
        Check(combinedLink.InferredArguments.GetValueOrDefault(new(firstOffset, 2)) == "int" &&
            combinedLink.InferredArguments.GetValueOrDefault(new(firstOffset + call.Text.Length + 1, 2)) == "short",
            "Shifted call belongs to the wrong file.");

        // Edits to the peer alone must invalidate a bound call, even if its spelling and offset stay fixed.
        var first = File("Help", "private T Pick<T>(T a,T b){return a;}");
        var second = File("Help", "private U Pick<U>(U a,U b){return b;}");
        var pick = Use("Pick(n,n+4)");
        var initial = Source(first, pick, "Pick", "int", 7);
        var changed = Source(second, pick, "Pick", "int", 11, initial);
        Source(first, pick, "Pick", "int", 7, changed);
        Retained(initial, 7);
        Reject(() => new GivePackage([app, pick], changed), "MS5106");
        var moved = new SourceText(pick.Text.Replace("namespace Kit;", "namespace Elsewhere;", StringComparison.Ordinal),
            pick.Path);
        var movedApp = new SourceText(app.Text.Replace("import Kit;", "import Elsewhere;", StringComparison.Ordinal),
            app.Path);
        Reject(() => new GivePackage([first, moved, movedApp], changed), "MS5106");
        Reject(() => new GivePackage([movedApp, moved, first]), "MS5106");
        var ordinary = File("Help", "private int Pick(int a,int b){return b;}");
        var revised = new GivePackage([pick, ordinary, app], initial);
        Check(revised.InferredArgumentAt(pick.Path, At(pick, "Pick")) == null &&
            revised.Model.Write().SequenceEqual(new GivePackage([app, ordinary, pick]).Model.Write()),
            "Removed template left stale evidence.");
        Retained(revised, 11);
        Source(first, pick, "Pick", "int", 7, revised);
        var one = GiveModule.Create("Kit", [first, pick]);
        var two = GiveModule.Create("Kit", [pick, second]);
        Reject(() => GiveModule.Read(two.Write(), Hash(one.Write())));
        var pinned = new GivePackage([app], modules: [one]);
        Retained(new GivePackage([app], pinned, modules: [two]), 11);
        Retained(pinned, 7);
        foreach (var edit in new[] { File("Help", identity), File("Help", "private T Pick<T>(T x){return x;}") })
        {
            Reject(() => new GivePackage([edit, pick, app], changed));
            Reject(() => new GivePackage([app, pick, edit]));
        }

        var array = File("Help", "private T[] Copy<T>(T[] xs){return xs;}");
        Source(array, Use("Copy(Append(int[](),n))[0]"), "Copy", "int", 7);
        var back = File("Help", "private T Echo<T>(T x){return Id<T>(x);}");
        Source(back, Use("Echo(n)", identity), "Echo", "int", 7);
        var own = Use("Id(Box(n)).value", "private record Box{int value;}");
        Source(id, own, "Id", "Box", 7);
        var kit = GiveModule.Create("Kit", [id, own]);
        var shadow = Client("Id(Evaluate(n))", "private int Id(int z){return z+1;}" +
            "private record Box{int other;}private record T{int y;}private record x{int z;}");
        Retained(new GivePackage([shadow], modules: [kit]), 8);
        var relocated = kit.Link(SyntaxTree.ParseGiveText(shadow));
        Scalar(relocated, 8);
        Check(relocated.InferredArguments.Values.Single() == "Box", "Generated label leaked into source facts.");

        var foreign = Client("Id(n)");
        Reject(() => new GivePackage([id, call, foreign]), "MS5106");
        Reject(() => new GivePackage([foreign], modules: [kit]), "MS5106");
        Check(!kit.Link(SyntaxTree.ParseGiveText(foreign)).Diagnostics.IsEmpty, "Foreign helper resolved.");
        Reject(() => new GivePackage([id, Use("Id(n)", identity), app]));
        Reject(() => new GivePackage([id, Use("Id(n)", "private int Id(int a){return a;}"), app]));
        Reject(() => new GivePackage([id, Use("n", "private int Bad(int n){return Id(false);}"), app]), "MS5109");

        // A caller may use the scalar facade, never a peer's private generic product signature.
        const string products = "private record Box<E>{E value;}" +
            "private Box<T> Make<T>(T x){return Box<T>(x);}private T Read<T>(Box<T> b){return b.value;}";
        var boxed = File("Help", products + "private T Reveal<T>(T x){return Read<T>(Make<T>(x));}");
        var facade = Source(boxed, Use("Reveal(n)"), "Reveal", "int", 7);
        var inaccessible = Use("Read(Make(n))");
        var exposed = File("Help", products + "private Box<T> Reveal<T>(T x){return Make<T>(x);}");
        var unused = Use("n", "private int Bad(int n){var x=Reveal(n);return n;}");
        var dormant = new GivePackage([boxed, unused, app], facade);
        Check(dormant.InferredArgumentAt(unused.Path, At(unused, "Reveal")) == "int", "Missing dormant call.");
        Reject(() => new GivePackage([exposed, unused, app], dormant), "GV2084");
        Reject(() => new GivePackage([boxed, inaccessible, app], facade), "GV2084");
        Reject(() => GiveModule.Create("Kit", [boxed, inaccessible]));
        var store = new SourceText("namespace Store;public record Cost{int value;}", "Store.gv");
        var storedCost = Use("n", "import Store;private int Price(Cost c){return Id(c).value;}");
        // The helper is shared. Its argument is a public record, not a private product.
        var partner = GiveModule.Create("Store", [store]);
        var sourceStore = new GivePackage([id, storedCost, app, store], entries: ["App.main"]);
        var sealedStore = new GivePackage([id, storedCost, app], modules: [partner], entries: ["App.main"]);
        Check(sourceStore.InferredArgumentAt(storedCost.Path, At(storedCost, "Id")) == "Cost" &&
            sealedStore.Model.Write().SequenceEqual(sourceStore.Model.Write()), "Peer lost the imported type.");
        Retained(sealedStore, 7);
        var live = Use("Price(Cost(n))", "import Store;private int Price(Cost c){return Id(c).value;}");
        Retained(new GivePackage([id, live, app], sealedStore, modules: [partner], entries: ["App.main"]), 7);
        var projected = Use("Price(Cost(n))", "import Store;private int Price(Cost c){return Id(c.value);}");
        Source(id, projected, "Id", "int", 7, modules: [partner]);
        var retainedKit = GiveModule.CreateWithImports("Kit", [id, storedCost], [partner], new());
        Retained(new GivePackage([app], modules: [retainedKit, partner], entries: ["App.main"]), 7);
        Reject(() => GiveModule.Link(SyntaxTree.ParseGiveText(app), [retainedKit, partner]), "GV2130");
        Console.WriteLine($"Peer inference passed {checks} checks.");
    }
}
