// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplateHelperPartnerChecks
{
    private const string TemplateSource =
        "namespace Template;public T[] One<T>(T x){return Append(T[](),x);}";
    private const string TypesSource = "namespace Types;public record Row{int value;}";
    private const string LeftSource = "namespace Left;import Template;import Types;" +
        "private T Lift<T>(T x){T[] xs=One<T>(x);foreach(var item in xs){return item;}return x;}" +
        "public int Left(int n){return Lift<int>(Row(n).value)+1;}";
    private const string RightSource = "namespace Right;import Template;" +
        "private record Secret{int value;}" +
        "private T Lift<T>(T x){foreach(var item in One<T>(x)){return item;}return x;}" +
        "public int Right(int n){return Lift<Secret>(Secret(n)).value+2;}";
    private const string AppSource = "namespace App;import Left;import Right;" +
        "private record Row{int value;}private record T{int value;}" +
        "private int xs(int n){return n+99;}private int[] Append(int[] a,int n){return a;}" +
        "public int main(int n){return Left(n)+Right(n);}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText File(string name, string source) => new(source, name + ".gv");
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse(Action action, string marker, string label)
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(marker, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        void Observe(Func<IterationOptions, object> run, int expected, string label)
        {
            int visits = 0;
            var options = new IterationOptions(2, e =>
            { if (e.Phase == IterationPhase.Visit) visits++; });
            var actual = run(options);
            Check(Equals(actual, expected) && visits == 2,
                $"{label}: expected {expected}/2, got {actual}/{visits}");
        }

        var templateFile = File("Template", TemplateSource);
        var typesFile = File("Types", TypesSource);
        var leftFile = File("Left", LeftSource);
        var rightFile = File("Right", RightSource);
        var app = File("App", AppSource);
        var template = GiveModule.Create("Template", [templateFile]);
        var types = GiveModule.Create("Types", [typesFile]);
        var left = GiveModule.CreateWithImports("Left", [leftFile], [template, types], new());
        var right = GiveModule.CreateWithImports("Right", [rightFile], [template], new());
        byte[] templateBytes = template.Write(), typesBytes = types.Write();
        byte[] leftBytes = left.Write(), rightBytes = right.Write();
        foreach (var bytes in new[] { leftBytes, rightBytes })
            Check(JsonDocument.Parse(bytes).RootElement.GetProperty("schema").GetString() == "give.module.v26",
                "Private projected helper version");
        Check(left.Dependencies.Length == 2 && right.Dependencies.Length == 1 &&
            left.Dependencies.Any(d => d.Name == "Template" && d.Sha256 == Hash(templateBytes)) &&
            left.Dependencies.Any(d => d.Name == "Types" && d.Sha256 == Hash(typesBytes)) &&
            right.Dependencies[0].Sha256 == Hash(templateBytes), "Wrapper dependency identity");

        byte[] directBytes = new GivePackage([app, leftFile, rightFile, templateFile, typesFile],
            entries: ["App.main"]).Model.Write();
        var images = new[] { leftBytes, rightBytes, templateBytes, typesBytes };
        foreach (var order in new[] { images, images.Reverse().ToArray() })
        {
            var loaded = GiveModule.ReadMany(order.Select(bytes => ((ReadOnlyMemory<byte>)bytes, Hash(bytes))), new());
            byte[] pinnedBytes = new GivePackage([app], modules: loaded, entries: ["App.main"]).Model.Write();
            Check(directBytes.SequenceEqual(pinnedBytes), "Source and pinned wrapper differ");
            var binding = GiveModule.Link(SyntaxTree.ParseGiveText(app), loaded).Plan();
            var scalar = binding.Scalar ?? throw new Exception(string.Join("\n", binding.Diagnostics));
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var direct = new EntryRunner(EntryPackage.Read(directBytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var pinned = new EntryRunner(EntryPackage.Read(pinnedBytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (int input in new[] { -3, 0, 7 })
            {
                int expected = 2 * input + 3;
                Observe(options => ScalarRunner.RunChecked(scalar, input, default, options),
                    expected, "scalar checked");
                Observe(options => ScalarRunner.Run(scalar, input, default, options),
                    expected, "scalar guided");
                foreach (var (runner, route) in new[] { (direct, "direct"), (pinned, "pinned") })
                {
                    Observe(options => runner.RunChecked([input], default, options),
                        expected, route + " checked");
                    Observe(options => runner.Run([input], default, options),
                        expected, route + " guided");
                }
            }
        }

        Refuse(() => GiveModule.ReadMany([(leftBytes, Hash(leftBytes)), (rightBytes, Hash(rightBytes)),
            (typesBytes, Hash(typesBytes))], new()), "Missing pinned module", "missing template pin");
        var changed = GiveModule.Create("Template", [File("Template", TemplateSource + "// changed\n")]);
        byte[] changedBytes = changed.Write();
        Refuse(() => GiveModule.ReadMany([(leftBytes, Hash(leftBytes)), (rightBytes, Hash(rightBytes)),
            (typesBytes, Hash(typesBytes)), (changedBytes, Hash(changedBytes))], new()),
            "Stale pin", "stale template pin");
        Refuse(() => GiveModule.CreateWithImports("Left", [File("Left", LeftSource.Replace(
            "import Types;", "import Types;import Types;", StringComparison.Ordinal))],
            [template, types], new()), "GV4001", "duplicate import");

        void RejectClient(string body, string label)
        {
            var source = File(label, "namespace App;import Right;public int main(int n){return " + body + ";}");
            Refuse(() => new GivePackage([source], modules: [right, template], entries: ["App.main"]),
                "MS5106", label + " package");
            var binding = GiveModule.Link(SyntaxTree.ParseGiveText(source), [right, template]).Plan();
            Check(binding.Scalar == null && binding.Diagnostics.Any(d => d.Code == "MS5106"),
                label + " scalar link");
        }
        RejectClient("Lift(n)", "private helper");
        RejectClient("Secret(n).value", "private record");
        RejectClient("One(n)[0]", "transitive template");
        var foreignRow = File("ForeignRow", LeftSource.Replace("Lift<int>(Row(n).value)",
            "Lift<Row>(Row(n)).value", StringComparison.Ordinal));
        var rowPartner = GiveModule.CreateWithImports("Left", [foreignRow], [template, types], new());
        var viaRows = new GivePackage([app], modules: [rowPartner, right, template, types], entries: ["App.main"]);
        var rows = new EntryRunner(viaRows.Model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Observe(options => rows.RunChecked([7], default, options), 17, "retained imported record");
        Observe(options => rows.Run([7], default, options), 17, "prepared imported record");
        Refuse(() => GiveModule.Link(SyntaxTree.ParseGiveText(app), [rowPartner, right, template, types]),
            "GV2130", "scalar relocation of imported record storage");

        var localRecord = File("LocalRecord", LeftSource.Replace("private T Lift",
            "private record Holder<T>{T value;}private T Lift", StringComparison.Ordinal));
        var recordPartner = GiveModule.CreateWithImports("Left", [localRecord], [template, types], new());
        var package = new GivePackage([app], modules: [recordPartner, right, template, types],
            entries: ["App.main"]);
        var runnerWithRecord = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("Unexpected host call"));
        Check(Equals(runnerWithRecord.RunChecked([7]), 17), "Local generic record package control");
        void CheckPartner(GiveModule partner)
        {
            var binding = GiveModule.Link(SyntaxTree.ParseGiveText(app), [partner, right, template, types]).Plan();
            var scalar = binding.Scalar ?? throw new Exception(string.Join("\n", binding.Diagnostics));
            Observe(options => ScalarRunner.RunChecked(scalar, 7, default, options), 17, "private record scalar");
            Observe(options => ScalarRunner.Run(scalar, 7, default, options), 17, "private record guided");
        }
        CheckPartner(recordPartner);
        var pairSource = File("Pair", LeftSource.Replace("private T Lift",
            "private record Pair<T,U>{T first;U second;}private T Lift", StringComparison.Ordinal));
        var pairPartner = GiveModule.CreateWithImports("Left", [pairSource], [template, types], new());
        CheckPartner(pairPartner);
        Console.WriteLine($"PASS {checks} private template partner checks");
    }
}
