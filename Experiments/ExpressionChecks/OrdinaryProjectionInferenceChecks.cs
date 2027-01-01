// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class OrdinaryProjectionInferenceChecks
{
    public static void Run()
    {
        int checks = 0;
        static SourceText File(string name, string text) => new(text, name + ".gv");
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
            checks++;
        }
        string Error(Func<GivePackage> build, string code, string label)
        {
            try { _ = build(); }
            catch (InvalidDataException error)
            {
                string head = error.Message.Split('\n')[0];
                Check(head.Contains("error " + code + ":", StringComparison.Ordinal), label + ": " + head);
                return head;
            }
            throw new Exception("Accepted " + label);
        }
        var kit = File("Kit", "namespace Kit;public T Id<T>(T x){return x;}");
        var data = File("Data", "namespace Data;public record Row{int value;}" +
            "public Row Make(int n){return Row(n);}");
        var spare = File("Spare", "namespace Spare;private record Row{int value;}" +
            "public int Touch(int n){return n;}");
        var changedType = File("Data", "namespace Data;public record Row{text value;}" +
            "public Row Make(int n){return Row(FormatInt(n));}");
        var removedField = File("Data", "namespace Data;public record Row{int other;}" +
            "public Row Make(int n){return Row(n);}");
        var kitModule = GiveModule.Create("Kit", [kit]);
        var dataModule = GiveModule.Create("Data", [data]);
        var spareModule = GiveModule.Create("Spare", [spare]);
        var textModule = GiveModule.Create("Data", [changedType]);
        var removedModule = GiveModule.Create("Data", [removedField]);
        byte[] kitBytes = kitModule.Write();
        byte[] dataBytes = dataModule.Write();
        kitModule = GiveModule.Read(kitBytes, Hash(kitBytes));
        dataModule = GiveModule.Read(dataBytes, Hash(dataBytes));
        SourceText App(string body, bool multiple = false) => File("App", "namespace App;import Kit;import Data;" +
            (multiple ? "import Spare;" : "") + body);
        const string body = "public int main(int n){Row row=Make(n);return Id(row.value);}";
        const string explicitBody = "public int main(int n){Row row=Make(n);return Id<int>(row.value);}";
        int RunValue(byte[] image, int n, bool checkedMode)
        {
            var runner = new EntryRunner(EntryPackage.Read(image).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            return (int)(checkedMode ? runner.RunChecked([n]) : runner.Run([n]));
        }
        GivePackage Package(SourceText app, GiveModule library, GivePackage? previous = null,
            bool multiple = false) => new([app], previous: previous,
                modules: multiple ? [kitModule, library, spareModule] : [kitModule, library],
                entries: ["App.main"]);
        void Compare(bool multiple)
        {
            var app = App(body, multiple);
            var explicitApp = App(explicitBody, multiple);
            var modules = multiple ? new[] { kitModule, dataModule, spareModule } : [kitModule, dataModule];
            byte[] direct = new GivePackage(multiple ? [app, kit, data, spare] : [app, kit, data],
                entries: ["App.main"]).Model.Write();
            byte[] pinned = Package(app, dataModule, multiple: multiple).Model.Write();
            byte[] explicitWire = Package(explicitApp, dataModule, multiple: multiple).Model.Write();
            Check(direct.SequenceEqual(pinned), "source/pin wire changed");
            Check(pinned.SequenceEqual(explicitWire), "short/explicit wire changed");
            var shortPlan = GiveModule.Link(SyntaxTree.ParseGiveText(app), [.. modules]).Plan().Scalar;
            var explicitPlan = GiveModule.Link(SyntaxTree.ParseGiveText(explicitApp), [.. modules]).Plan().Scalar;
            Check(shortPlan != null && explicitPlan != null && shortPlan.Write() == explicitPlan.Write(),
                "short/explicit scalar plan changed");
            foreach (int n in new[] { 0, 3 })
            {
                Check(RunValue(pinned, n, true) == n, "checked projection");
                Check(RunValue(pinned, n, false) == n, "guided projection");
            }
        }
        Compare(false);
        Compare(true); // A private same-named record in another import cannot supply evidence.

        var appBase = App(body);
        var previous = Package(appBase, dataModule);
        string ColdWarm(SourceText app, GiveModule module, string code, string label)
        {
            string cold = Error(() => Package(app, module), code, label + " cold");
            string warm = Error(() => Package(app, module, previous), code, label + " warm");
            Check(cold == warm && cold.StartsWith("App.gv(1,", StringComparison.Ordinal),
                label + " location changed with prior package");
            return cold;
        }
        ColdWarm(appBase, textModule, "MS5109", "field changed from int to text");
        string missing = ColdWarm(appBase, removedModule, "MS5100", "field removed with omitted type argument");
        Check(missing.StartsWith($"App.gv(1,{appBase.Text.LastIndexOf("value", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "inferred field diagnostic moved off its field");
        var explicitAppBase = App(explicitBody);
        string explicitMissing = ColdWarm(explicitAppBase, removedModule, "MS5100",
            "field removed with explicit type argument");
        Check(explicitMissing.StartsWith($"App.gv(1,{explicitAppBase.Text.LastIndexOf("value", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "explicit field diagnostic moved off its field");
        const string same = "private T Same<T>(T first,T second){return first;}";
        var conflict = App(same + body.Replace("Id(row.value)", "Same(row.value,true)"));
        string mismatch = ColdWarm(conflict, dataModule, "GV2084", "conflicting projected and literal types");
        Check(mismatch.StartsWith($"App.gv(1,{conflict.Text.LastIndexOf("Same(", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "conflicting arguments must identify the helper");
        var newTextApp = App("public int main(int n){Row row=Make(n);return Length(Id(row.value));}");
        byte[] coldText = Package(newTextApp, textModule).Model.Write();
        byte[] warmText = Package(newTextApp, textModule, previous).Model.Write();
        Check(coldText.SequenceEqual(warmText), "edited source and module used stale type");
        var explicitTextApp = App("public int main(int n){Row row=Make(n);" +
            "return Length(Id<text>(row.value));}");
        Check(coldText.SequenceEqual(Package(explicitTextApp, textModule).Model.Write()),
            "int-to-text edit changed explicit/inferred wire");
        var inferredTextPlan = GiveModule.Link(SyntaxTree.ParseGiveText(newTextApp),
            [kitModule, textModule]).Plan().Scalar;
        var explicitTextPlan = GiveModule.Link(SyntaxTree.ParseGiveText(explicitTextApp),
            [kitModule, textModule]).Plan().Scalar;
        Check(inferredTextPlan != null && explicitTextPlan != null &&
            inferredTextPlan.Write() == explicitTextPlan.Write(),
            "int-to-text edit changed explicit/inferred scalar plan");
        Check(RunValue(coldText, 3, true) == 1 && RunValue(coldText, 12, false) == 2,
            "changed text field result");
        Check(Package(appBase, dataModule).Model.Write().SequenceEqual(previous.Model.Write()),
            "old pin or source snapshot changed");

        var whole = App("public int main(int n){Row row=Make(n);var copy=Id(row);return copy.value;}");
        var wholeExplicit = App("public int main(int n){Row row=Make(n);" +
            "var copy=Id<Row>(row);return copy.value;}");
        var expected = new GivePackage([whole, kit, data], entries: ["App.main"]).Model.Write();
        foreach (var client in new[] { whole, wholeExplicit })
        {
            Check(Package(client, dataModule).Model.Write().SequenceEqual(expected) &&
                Package(client, dataModule, previous).Model.Write().SequenceEqual(expected),
                "Foreign argument disagreed across source, pin or warm edit.");
            Check(RunValue(expected, 3, true) == 3 && RunValue(expected, 3, false) == 3,
                "Foreign record argument lost its field.");
            ColdWarm(client, textModule, "MS5109", "changed field of a whole record argument");
        }
        // A host declaration keeps the previous boundary, even if unused.
        SourceText WithRead(SourceText app) => File("App", app.Text.Replace("public int main",
            "read int Rate(int n);public int main", StringComparison.Ordinal));
        var read = WithRead(whole);
        string foreign = ColdWarm(read, dataModule, "GV2084", "foreign argument in read package");
        Check(foreign.StartsWith($"App.gv(1,{read.Text.LastIndexOf("Id(", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "foreign record refusal moved off its call");
        ColdWarm(WithRead(wholeExplicit), dataModule, "GV2084", "explicit foreign argument in read package");
        var privateType = File("App", "namespace App;import Kit;import Spare;" +
            "public int main(int n){var row=Row(n);return Id(row.value);}");
        string privateCold = Error(() => new GivePackage([privateType],
            modules: [kitModule, spareModule], entries: ["App.main"]), "MS5106", "private record cold");
        string privateWarm = Error(() => new GivePackage([privateType], previous: previous,
            modules: [kitModule, spareModule], entries: ["App.main"]), "MS5106", "private record warm");
        Check(privateCold == privateWarm, "private record location changed with prior package");

        // Ordinary record fields have their record's visibility. A template's
        // private field supplies no evidence and remains inaccessible explicitly.
        var box = File("Box", "namespace Box;public record Boxed<T>{T value;private T hidden;}" +
            "public Boxed<T> MakeBox<T>(T x){return Boxed<T>(x,x);}");
        var boxModule = GiveModule.Create("Box", [box]);
        var boxApp = File("App", "namespace App;import Kit;import Box;" +
            "public int main(int n){var box=MakeBox<int>(n);return Id(box.hidden);}");
        var boxExplicit = File("App", boxApp.Text.Replace("Id(box.hidden)", "Id<int>(box.hidden)",
            StringComparison.Ordinal));
        var publicBox = File("App", boxApp.Text.Replace("box.hidden", "box.value", StringComparison.Ordinal));
        var boxPrevious = new GivePackage([publicBox], modules: [kitModule, boxModule], entries: ["App.main"]);
        string boxCold = Error(() => new GivePackage([boxApp], modules: [kitModule, boxModule],
            entries: ["App.main"]), "GV2090", "private field omitted type argument cold");
        string boxWarm = Error(() => new GivePackage([boxApp], previous: boxPrevious,
            modules: [kitModule, boxModule], entries: ["App.main"]), "GV2090",
            "private field omitted type argument warm");
        Check(boxCold == boxWarm, "private field omission location changed with prior package");
        Check(boxCold.StartsWith($"App.gv(1,{boxApp.Text.LastIndexOf("hidden", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "private field diagnostic moved off its field");
        var boxConflict = File("App", publicBox.Text.Replace("public int main", same + "public int main")
            .Replace("Id(box.value)", "Same(box.value,true)"));
        string BoxMismatch(GivePackage? prior) => Error(() => new GivePackage([boxConflict], previous: prior,
            modules: [kitModule, boxModule], entries: ["App.main"]), "GV2084", "conflicting template field input");
        var boxMismatch = BoxMismatch(null);
        Check(boxMismatch == BoxMismatch(boxPrevious) && boxMismatch.StartsWith(
            $"App.gv(1,{boxConflict.Text.LastIndexOf("Same(", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "conflicting template argument diagnostic moved off its call");
        string boxExplicitCold = Error(() => new GivePackage([boxExplicit],
            modules: [kitModule, boxModule], entries: ["App.main"]), "GV2090",
            "private field explicit type argument cold");
        string boxExplicitWarm = Error(() => new GivePackage([boxExplicit], previous: boxPrevious,
            modules: [kitModule, boxModule], entries: ["App.main"]), "GV2090",
            "private field explicit type argument warm");
        Check(boxExplicitCold == boxExplicitWarm, "private field explicit location changed with prior package");
        Check(boxExplicitCold.StartsWith($"App.gv(1,{boxExplicit.Text.LastIndexOf("hidden", StringComparison.Ordinal) + 1}):",
            StringComparison.Ordinal), "private field explicit diagnostic moved off its field");
        Console.WriteLine($"PASS {checks} ordinary projection inference checks");
    }
}
