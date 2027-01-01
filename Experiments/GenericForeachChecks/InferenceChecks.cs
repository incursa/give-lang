// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class InferenceChecks
{
    private const string Id = "private T Id<T>(T x){return x;}";
    private const string Left = "private T Left<T>(T x,T y){return x;}";
    private const string Series = "private record Series<E>{E[] values;}";
    private const string Size = "private int Size<T>(Series<T> xs){return Count(xs.values);}";
    private const string Box = "private record Box{int value;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
            checks++;
        }
        static SourceText File(string body, string name = "App") => new("namespace " + name + ";" + body, name + ".gv");
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static ScalarPlan Plan(GiveBinding binding)
        {
            var result = binding.Plan();
            return result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
        }
        void Scalar(ScalarPlan plan, int expected)
        {
            Check(ScalarRunner.RunChecked(plan, 7).Equals(expected) && ScalarRunner.Run(plan, 7).Equals(expected),
                "Wrong scalar result.");
        }
        void Retained(GivePackage package, int expected)
        {
            var entry = EntryPackage.Read(package.Model.Write()).Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host call."));
            Check(runner.RunChecked([7]).Equals(expected) && runner.Run([7]).Equals(expected), "Wrong retained result.");
        }
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception(reason);
        }

        void Compare(string helpers, string statements, int expected, string actual = "int")
        {
            SourceText Source(string type) => File(helpers + "public int main(int n){" +
                statements.Replace("?", type, StringComparison.Ordinal) + "}");
            var file = Source("");
            var tree = SyntaxTree.ParseGiveText(file);
            var baseline = Source("<" + actual + ">");
            var plan = Plan(DataCompiler.BindGive(tree));
            Scalar(plan, expected);
            Check(plan.Write() == Plan(DataCompiler.BindGive(SyntaxTree.ParseGiveText(baseline))).Write(),
                "Explicit and inferred scalar plans differ for " + statements);
            var old = new GivePackage([baseline]);
            var package = new GivePackage([file], old);
            Check(package.Model.Write().SequenceEqual(old.Model.Write()), "Inferred retained plan differs for " + statements);
            Retained(package, expected);
            foreach (var view in new[] { tree, package.SourceTree(file.Path)! })
            {
                int open = file.Text.IndexOf("main(int n){", StringComparison.Ordinal) + "main(int n){".Length +
                    statements.IndexOf('?');
                Check(view.ToFullString() == file.Text && view.Root.DescendantNodes().OfType<InvocationSyntax>()
                    .Any(c => c.Name.Span.End == open && c.TypeArgument == null), "Source changed for " + statements);
            }
        }

        Compare(Id, "return Id?(3);", 3);
        Compare(Id, "return Id?(n);", 7);
        Compare(Id, "var x=n;var y=x;return Id?(y);", 7);
        Compare(Id, "int x=n;var y=Id?(x);return y;", 7);
        Compare(Id, "var a=Id?(n);var b=Id?(4);return a+b;", 11);
        Compare(Left, "return Left?(n,2);", 7);
        Compare(Box + Id, "var x=Box(n);var r=Id?(x);return r.value;", 7, "Box");
        Compare(Series + Size, "return Size?(Series<int>(Append(int[](),n)));", 1);
        Compare(Series + Size, "var xs=Series<int>(Append(int[](),n));return Size?(xs);", 1);
        Compare(Series + "private T Last<T>(Series<T> xs,T seed){var r=seed;foreach(T x in xs.values){r=x;}return r;}",
            "var xs=Series<int>(Append(int[](),n));return Last?(xs,0);", 7);
        const string count = "private int LengthOf<T>(T[] xs){return Count(xs);}";
        Compare(count, "return LengthOf?(int[]());", 0);
        Compare(count, "int[] xs=Append(int[](),n);return LengthOf?(xs);", 1);
        Compare(Id, "var ok=Id?(true);if(ok){return n;}else{return 0;}", 7, "bool");

        var local = File(Series + Size + "private int Len(Series<int> xs){return Size(xs);}" +
            "public int main(int n){return Len(Series<int>(int[]()));}");
        Scalar(Plan(DataCompiler.BindGive(SyntaxTree.ParseGiveText(local))), 0);
        Retained(new GivePackage([local]), 0);
        var simultaneous = File(Id + "public int main(int n){var x=Id(n);var y=Id(true);if(y){return x;}else{return 0;}}");
        var simultaneousTree = SyntaxTree.ParseGiveText(simultaneous);
        var simultaneousPlan = Plan(DataCompiler.BindGive(simultaneousTree)).Write();
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 2 }, _ =>
        {
            if (Plan(DataCompiler.BindGive(simultaneousTree)).Write() != simultaneousPlan)
                throw new Exception("Inference depended on another binding of the same tree.");
        });
        var before = new GivePackage([simultaneous]);
        Retained(before, 7);
        var moved = File(Id + "public int main(int n){var x=Id(false);var y=Id(5);if(x){return n;}else{return y;}}");
        var after = new GivePackage([moved], before);
        Retained(after, 5);
        Check(after.Model.Write().SequenceEqual(new GivePackage([moved]).Model.Write()), "Stale call position.");
        Retained(before, 7);

        void Refused(string declarations, string body, string call, string code = "GV2084")
        {
            var file = File(declarations + "public int main(int n){" + body + "}");
            var tree = SyntaxTree.ParseGiveText(file);
            var issues = DataCompiler.BindGive(tree).Diagnostics;
            Check(tree.Diagnostics.IsEmpty && issues.Any(d => d.Code == code &&
                d.Span.Start == file.Text.LastIndexOf(code == "GV2084" ? call + "(" : call, StringComparison.Ordinal)),
                "Lost call diagnostic for " + body + " " + string.Join("\n", issues));
            Reject(() => new GivePackage([file]), "Retained call unexpectedly bound.");
        }
        Refused(Id, "return Id(unknown);", "unknown", "MS5105");
        Refused(Id, "return Id(n,n);", "Id");
        Refused(Id, "return Id(9999999999999999999999999);", "9999999999999999999999999", "MS5116");
        Refused(Left, "return Left(n,false);", "Left");
        Refused(Left, "return Left(n,3L);", "Left");
        Refused(Box + "private record Other{int value;}" + Left,
            "var v=Left(Box(n),Other(n));return v.value;", "Left");
        // The bound constructor identifies the local nominal, even when
        // its name can also be a contextual primitive.
        var alias = File("private record byte{int value;}" + Id +
            "public int main(int n){var v=Id(byte(n));return v.value;}");
        var aliasPackage = new GivePackage([alias]);
        var explicitAlias = new SourceText(alias.Text.Replace("Id(byte(n))", "Id<byte>(byte(n))"), alias.Path);
        Check(aliasPackage.Model.Write().SequenceEqual(new GivePackage([explicitAlias]).Model.Write()),
            "The contextual record lost its owner.");
        Retained(aliasPackage, 7);
        Refused(Series + "private Series<T> Empty<T>(){return Series<T>(T[]());}",
            "Series<int> x=Empty();return Count(x.values);", "Empty");
        Refused(Series + Size, "var xs=Series<int>(int[]());return Size(int[]());", "Size");
        Refused(Series + "private T Last<T>(Series<T> xs,T seed){return seed;}",
            "var xs=Series<int>(int[]());var r=Last(xs,false);return n;", "Last");
        Compare(Id + "private int Get(int n){return n;}", "return Id?(Get(n));", 7);
        var unread = File(Id + "private T Bad<T>(T x){return 1;}public int main(int n){return Id(n);}");
        Check(DataCompiler.BindGive(SyntaxTree.ParseGiveText(unread)).Diagnostics.Any(d => d.Code == "GV2082"),
            "A dormant invalid template escaped checking.");
        var wrong = File(Id + "public int main(int n){return Id<int>(false);}");
        Check(DataCompiler.BindGive(SyntaxTree.ParseGiveText(wrong)).Diagnostics is [{ Code: "MS5108" } issue] &&
            issue.Span.Start == wrong.Text.IndexOf("false", StringComparison.Ordinal), "Changed explicit type error.");

        var client = File("import Kit;public int main(int n){return Read(n);}");
        var use = SyntaxTree.ParseGiveText(client);
        static SourceText Library(string body) => File(body, "Kit");
        var explicitLib = Library(Id + "public int Read(int n){return Id<int>(n);}");
        var oldBytes = GiveModule.Create("Kit", [explicitLib]).Write();
        // Measured on the unmodified Give .37 compiler.
        Check(Pin(oldBytes) == "da2537550c5da080a3a46db55a1de9caf416d056c9b8bba89e46c578d198d054",
            "An explicit v11 module changed.");
        var first = Library(Box + Id + "public int Read(int n){var b=Box(n);var r=Id(b);return r.value;}");
        var second = Library(Series + Size + "public int Read(int n){return Size(Series<int>(int[]()));}");
        GivePackage? warm = null;
        foreach (var file in new[] { first, second, first })
        {
            int expected = file == first ? 7 : 0;
            var image = GiveModule.Create("Kit", [file]).Write();
            var module = GiveModule.Read(image, Pin(image));
            Check(module.Write().SequenceEqual(image), "Module reload changed the original source.");
            Reject(() => GiveModule.Read(image, Pin(oldBytes)), "Stale pin accepted.");
            Scalar(Plan(module.Link(use)), expected);
            Scalar(Plan(GiveModule.Link(use, [module])), expected);
            Retained(new GivePackage([file, client]), expected);
            var cold = new GivePackage([client], modules: [module]);
            warm = new GivePackage([client], warm, modules: [module]);
            Check(cold.Model.Write().SequenceEqual(warm.Model.Write()), "Stale module inference.");
            Retained(warm, expected);
        }
        // A same-spelled record belongs to a different lexical owner. Rebind
        // both copies of Id without capturing the other module's argument.
        var consumer = File("import Kit;" + Box + Id +
            "public int main(int n){var r=Id(Box(n));return Read(r.value);}");
        var partner = GiveModule.Create("Kit", [first]);
        Scalar(Plan(partner.Link(SyntaxTree.ParseGiveText(consumer))), 7);
        Retained(new GivePackage([consumer], modules: [partner]), 7);

        var foreign = File("import Kit;" + Id +
            "private Ticket Copy(Ticket t){return Id(t);}public int main(int n){return n;}");
        var tickets = GiveModule.Create("Kit", [Library("public record Ticket{int value;}")]);
        Retained(new GivePackage([foreign], modules: [tickets]), 7);
        var forwarded = new SourceText(foreign.Text.Replace("return n;", "return Copy(Ticket(n)).value;"), foreign.Path);
        Retained(new GivePackage([forwarded], modules: [tickets]), 7);
        Check(tickets.Link(SyntaxTree.ParseGiveText(foreign)).Diagnostics.Any(d => d.Code == "GV2084"),
            "An imported record specialized a private helper in a link.");

        var neighbor = new SourceText("namespace Kit;private int Unrelated(int x){return x;}", "Other.gv");
        var joined = GiveModule.Create("Kit", [neighbor, first]);
        Scalar(Plan(joined.Link(use)), 7);
        Retained(new GivePackage([client, neighbor, first]), 7);
        Check(joined.UsesInferredCalls && !joined.UsesPeerHelpers, "A same-file call became a peer call.");
        var other = new SourceText("namespace Kit;public int Read(int n){return Id(n);}", "Caller.gv");
        var shared = GiveModule.Create("Kit", [Library(Id), other]);
        Check(shared.UsesInferredCalls && shared.UsesPeerHelpers, "Missing inferred peer call.");
        Scalar(Plan(shared.Link(use)), 7);
        Retained(new GivePackage([client, Library(Id), other]), 7);
        Reject(() => new GivePackage([File("import Kit;public int main(int n){return Id(n);}"), first]),
            "A foreign client reached a private declaration.");
        Console.WriteLine($"Private generic inference passed {checks} checks.");
    }
}
