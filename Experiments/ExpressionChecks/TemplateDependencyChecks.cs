// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplateDependencyChecks
{
    private const string Unary = "namespace Template;public T Id<T>(T x){return x;}";
    private const string Wrapper22 = "namespace Wrapper;import Template;" +
        "private int Adjust(int n){return Id<int>(n)+1;}public int Run(int n){return Adjust(n);}";
    private const string Lists = "namespace Template;" +
        "public record Series<T>{T[] items;}" +
        "public Series<T> One<T>(T x){return Series<T>(Append(T[](),x));}" +
        "public T Last<T>(T[] xs,T seed){T result=seed;T[] alias=xs;" +
        "foreach(T item in alias){result=item;}return result;}";
    private const string Wrapper24 = "namespace Wrapper;import Template;" +
        "private int Adjust(int n){return Last<int>(One<int>(n,\n).items,0)+1;}" +
        "public int Run(int n){return Adjust(n);}";
    private const string Partner = "namespace Partner;" +
        "private int Adjust(int n){return n+99;}public int Bump(int n){return n+3;}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText File(string name, string text) => new(text, name + ".gv");
        static string Schema(byte[] bytes) => JsonDocument.Parse(bytes).RootElement.GetProperty("schema").GetString()!;
        void Equal(object actual, object expected, string context)
        {
            if (!Equals(actual, expected)) throw new Exception($"{context}: expected {expected}, got {actual}");
            checks++;
        }
        void Refuse(Action action, string expected, string context)
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + context);
        }
        void Observe(Func<IterationOptions, object> run, int expected, int visits, string context)
        {
            int seen = 0;
            var options = new IterationOptions(8, step =>
            { if (step.Phase == IterationPhase.Visit) seen++; });
            Equal(run(options), expected, context);
            Equal(seen, visits, context + " visits");
        }
        static object Outcome(Func<object> run)
        {
            try { return run(); }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
        }
        void Case(string templateText, string wrapperText, string templateSchema, string wrapperSchema,
            bool partner, Func<int, int> oracle)
        {
            var templateSource = File("Template", templateText);
            var wrapperSource = File("Wrapper", wrapperText);
            var template = GiveModule.Create("Template", [templateSource]);
            var wrapper = GiveModule.CreateWithImports("Wrapper", [wrapperSource], [template], new());
            byte[] templateBytes = template.Write(), wrapperBytes = wrapper.Write();
            Equal(Schema(templateBytes), templateSchema, "Template reader version");
            Equal(Schema(wrapperBytes), wrapperSchema, "Dependency reader version");
            Equal(wrapper.Dependencies.Length, 1, "Direct template dependency");
            Equal(wrapper.Dependencies[0].Sha256, Hash(templateBytes), "Pinned template identity");
            var partnerSource = File("Partner", Partner);
            GiveModule? ordinary = partner ? GiveModule.Create("Partner", [partnerSource]) : null;
            string appText = "namespace App;import Wrapper;" + (partner ? "import Partner;" : "") +
                "private int Adjust(int n){return n+999;}public int main(int n){return " +
                (partner ? "Run(Bump(n))" : "Run(n)") + ";}";
            var app = File("App", appText);
            var sourceFiles = partner ? new[] { app, wrapperSource, templateSource, partnerSource } :
                [app, wrapperSource, templateSource];
            byte[] sourcePackage = new GivePackage([.. sourceFiles], entries: ["App.main"]).Model.Write();
            GiveModule[] baseOrder = ordinary == null ? [wrapper, template] : [wrapper, template, ordinary];
            foreach (var order in new[] { baseOrder, baseOrder.Reverse().ToArray() })
            {
                var images = order.Select(m => (Document: (ReadOnlyMemory<byte>)m.Write(), Pin: Hash(m.Write())));
                var loaded = GiveModule.ReadMany(images, new());
                var root = loaded.Single(m => m.Name == "Wrapper");
                var deps = loaded.Where(m => m.Name != "Wrapper").ToArray();
                var pinned = new GivePackage([app], modules: loaded, entries: ["App.main"]).Model.Write();
                if (!sourcePackage.SequenceEqual(pinned)) throw new Exception("Source and sealed dependency differ");
                checks++;
                var package = new EntryRunner(EntryPackage.Read(pinned).Link(["App.main"], [])["App.main"],
                    (_, _) => throw new Exception("Unexpected host call"));
                var bound = root.LinkWithImports(SyntaxTree.ParseGiveText(app), [.. deps], new()).Plan();
                var scalar = bound.Scalar ?? throw new Exception(string.Join("\n", bound.Diagnostics));
                scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
                foreach (int n in new[] { -1, 0, 7 })
                {
                    int expected = oracle(n);
                    int visits = partner ? 1 : 0;
                    Observe(options => ScalarRunner.RunChecked(scalar, n, default, options),
                        expected, visits, "linked checked");
                    Observe(options => ScalarRunner.Run(scalar, n, default, options),
                        expected, visits, "linked guided");
                    Observe(options => package.RunChecked([n], default, options),
                        expected, visits, "package checked");
                    Observe(options => package.Run([n], default, options),
                        expected, visits, "package guided");
                }
            }
            Refuse(() => GiveModule.ReadMany([(wrapperBytes, Hash(wrapperBytes))], new()), "Missing pinned module",
                "missing template closure");
            var changedTemplate = GiveModule.Create("Template", [File("Template", templateText + "// changed\n")]);
            var changedBytes = changedTemplate.Write();
            Refuse(() => GiveModule.ReadMany([(wrapperBytes, Hash(wrapperBytes)),
                (changedBytes, Hash(changedBytes))], new()), "Stale pin", "stale template dependency");
            var extra = GiveModule.Create("Extra", [File("Extra", "namespace Extra;public int Other(int n){return n;}")]);
            Refuse(() => GiveModule.CreateWithImports("Wrapper", [wrapperSource], [template, extra], new()),
                "outside the declared import closure",
                "outside closure module");
            Refuse(() => wrapper.LinkWithImports(SyntaxTree.ParseGiveText(app),
                    [.. baseOrder.Where(m => m.Name != "Wrapper"), extra], new()).Plan(),
                "outside the declared import closure", "outside closure link");
            var leaked = File("Leak", "namespace App;import Wrapper;public int main(int n){return " +
                (templateText == Unary ? "Id(n)" : "Last(int[](),n)") + ";}");
            Refuse(() => new GivePackage([leaked], modules: [wrapper, template], entries: ["App.main"]),
                "MS5106",
                "transitive template exposure");
            var privateName = File("Private", "namespace App;import Wrapper;public int main(int n){return Adjust(n);}");
            Refuse(() => new GivePackage([privateName], modules: [wrapper, template], entries: ["App.main"]),
                "MS5106",
                "private wrapper alias");
            foreach (var (source, context) in new[] { (leaked, "transitive template link"),
                (privateName, "private wrapper link") })
            {
                var rejected = wrapper.LinkWithImports(SyntaxTree.ParseGiveText(source), [template], new()).Plan();
                if (rejected.Scalar != null || !rejected.Diagnostics.Any(d => d.Code == "MS5106"))
                    throw new Exception("Accepted " + context);
                checks++;
            }
            var revisedSource = File("Wrapper", wrapperText.Replace("+1;", "+2;", StringComparison.Ordinal));
            var revised = GiveModule.CreateWithImports("Wrapper", [revisedSource], [template], new());
            if (Hash(revised.Write()) == Hash(wrapperBytes)) throw new Exception("Edited body reused old pin");
            var revisedApp = File("App", "namespace App;import Wrapper;public int main(int n){return Run(n);}");
            var oldPackage = new GivePackage([revisedApp], modules: [wrapper, template], entries: ["App.main"]);
            var newPackage = new GivePackage([revisedApp], modules: [revised, template], entries: ["App.main"]);
            foreach (var (model, expected) in new[] { (oldPackage.Model, 8), (newPackage.Model, 9) })
            {
                var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"],
                    (_, _) => throw new Exception("Unexpected host call"));
                Equal(runner.RunChecked([7]), expected, "Edited dependency behavior");
            }
            string faultExpression = partner ? "Last<int>(One<int>(1/n,\n).items,0)" : "Id<int>(1/n)";
            var faultSource = File("Wrapper", wrapperText.Replace("public int Run",
                "public int Fault(int n){return " + faultExpression + ";}public int Run", StringComparison.Ordinal));
            var faultWrapper = GiveModule.CreateWithImports("Wrapper", [faultSource], [template], new());
            var faultApp = File("FaultApp", "namespace App;import Wrapper;public int main(int n){return Fault(n);}");
            var faultFiles = new[] { faultApp, faultSource, templateSource };
            var directFault = new GivePackage([.. faultFiles], entries: ["App.main"]).Model.Write();
            var pinnedFault = new GivePackage([faultApp], modules: [faultWrapper, template],
                entries: ["App.main"]).Model.Write();
            if (!directFault.SequenceEqual(pinnedFault)) throw new Exception("Faulting dependency changed on pin");
            checks++;
            var faultRunner = new EntryRunner(EntryPackage.Read(pinnedFault).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var faultBound = faultWrapper.LinkWithImports(SyntaxTree.ParseGiveText(faultApp), [template], new()).Plan();
            var faultScalar = faultBound.Scalar ?? throw new Exception(string.Join("\n", faultBound.Diagnostics));
            foreach (int n in new[] { 0, 2 })
            {
                object expected = n == 0 ? (object)ScalarFailure.DivisionByZero : 0;
                Equal(Outcome(() => faultRunner.RunChecked([n])), expected, "fault package checked");
                Equal(Outcome(() => faultRunner.Run([n])), expected, "fault package guided");
                Equal(Outcome(() => ScalarRunner.RunChecked(faultScalar, n)), expected, "fault link checked");
                Equal(Outcome(() => ScalarRunner.Run(faultScalar, n)), expected, "fault link guided");
            }
            var oldLink = wrapper.LinkWithImports(SyntaxTree.ParseGiveText(revisedApp), [template], new()).Plan();
            var newLink = revised.LinkWithImports(SyntaxTree.ParseGiveText(revisedApp), [template], new()).Plan();
            if (oldLink.Scalar is not { } prior || newLink.Scalar is not { } current)
                throw new Exception("Edited wrapper lost standalone link");
            Equal(ScalarRunner.RunChecked(prior, 7), 8, "Previous dependency scalar");
            Equal(ScalarRunner.RunChecked(current, 7), 9, "Edited dependency scalar");
        }
        Case(Unary, Wrapper22, "give.module.v12", "give.module.v22", false, n => n + 1);
        Case(Lists, Wrapper24, "give.module.v23", "give.module.v24", true, n => n + 4);
        Console.WriteLine($"PASS {checks} indirect template dependency checks");
    }
}
