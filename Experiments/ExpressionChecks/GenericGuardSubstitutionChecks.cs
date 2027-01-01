// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericGuardSubstitutionChecks
{
    private const string Library = "namespace Lists;" +
        "public T[] Keep<T>(T[] xs,int flag){var result=T[]();foreach(var item in xs){" +
        "if(flag>0){result=Append(result,item);}}return result;}" +
        "public T[] Replace<T>(T[] xs,int flag,T seed){var result=T[]();foreach(var item in xs){" +
        "if(flag>0){result=Append(result,item);}else{result=Append(result,seed);}}return result;}";

    public static void Run()
    {
        int checks = 0;
        static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }
        void Refuse(Action action, string code, string label)
        {
            try { action(); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Accepted " + label);
        }
        void Observe(Func<IterationOptions, object> run, int expected, int visits, string label)
        {
            int seen = 0;
            var options = new IterationOptions(visits, e =>
            { if (e.Phase == IterationPhase.Visit) seen++; });
            object value = run(options);
            Check(Equals(value, expected) && seen == visits,
                $"{label}: expected {expected}/{visits}, got {value}/{seen}");
        }
        void Compare(SourceText app, SourceText library, GiveModule module,
            (int Input, int Result, int Visits)[] cases)
        {
            byte[] direct = new GivePackage([app, library], entries: ["App.main"]).Model.Write();
            byte[] pinned = new GivePackage([app], modules: [module], entries: ["App.main"]).Model.Write();
            Check(direct.SequenceEqual(pinned), "Source/pin package differs: " + app.Text);
            var bound = GiveModule.Link(SyntaxTree.ParseGiveText(app), [module]).Plan();
            var scalar = bound.Scalar ?? throw new Exception(string.Join("\n", bound.Diagnostics));
            var directRunner = new EntryRunner(EntryPackage.Read(direct).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var pinnedRunner = new EntryRunner(EntryPackage.Read(pinned).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            foreach (var (n, answer, visits) in cases)
            {
                Observe(options => ScalarRunner.RunChecked(scalar, n, default, options),
                    answer, visits, "scalar checked");
                Observe(options => ScalarRunner.Run(scalar, n, default, options),
                    answer, visits, "scalar guided");
                foreach (var (runner, route) in new[] { (directRunner, "direct"), (pinnedRunner, "pinned") })
                {
                    Observe(options => runner.RunChecked([n], default, options),
                        answer, visits, route + " checked");
                    Observe(options => runner.Run([n], default, options),
                        answer, visits, route + " guided");
                }
                if (app.Path == "Ints.gv" && n == 2)
                {
                    void Quota(Func<IterationOptions, object> run, string route)
                    {
                        int seen = 0;
                        try { _ = run(new IterationOptions(1, e =>
                            { if (e.Phase == IterationPhase.Visit) seen++; })); }
                        catch (IterationLimitException error) when (error.Limit == 1)
                        { Check(seen == 1, route + " exceeded quota after wrong visit count"); return; }
                        throw new Exception(route + " ignored visit quota");
                    }
                    Quota(options => ScalarRunner.RunChecked(scalar, n, default, options), "scalar quota");
                    Quota(options => directRunner.RunChecked([n], default, options), "direct quota");
                    Quota(options => pinnedRunner.Run([n], default, options), "pinned quota");
                }
            }
        }

        // This accepted concrete source is the oracle for the open helper.
        var ordinary = new SourceText("namespace App;" +
            "private int[] KeepInt(int[] xs,int flag){var result=int[]();foreach(var item in xs){" +
            "if(flag>0){result=Append(result,item);}}return result;}" +
            "public int main(int n){return Count(KeepInt(Append(int[](),n),n));}", "Ordinary.gv");
        var ordinaryPlan = DataCompiler.BindGive(SyntaxTree.ParseGiveText(ordinary)).Plan();
        Check(ordinaryPlan.Scalar != null && Equals(ScalarRunner.RunChecked(ordinaryPlan.Scalar, 2), 1) &&
            Equals(ScalarRunner.RunChecked(ordinaryPlan.Scalar, 0), 0), "Ordinary guarded foreach oracle");

        var library = new SourceText(Library, "Lists.gv");
        var module = GiveModule.Create("Lists", [library]);
        byte[] moduleBytes = module.Write();
        Check(JsonDocument.Parse(moduleBytes).RootElement.GetProperty("schema").GetString() == "give.module.v29",
            "Guarded generic module version");
        var pinnedModule = GiveModule.Read(moduleBytes, Hash(moduleBytes));
        byte[] relabeled = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(moduleBytes)
            .Replace("give.module.v29", "give.module.v23", StringComparison.Ordinal));
        Refuse(() => GiveModule.Read(relabeled, Hash(relabeled)), "GV2126", "relabelled guarded helper");
        Compare(new SourceText("namespace App;import Lists;public int main(int n){" +
            "var xs=Append(Append(int[](),n),n+2);return Count(Keep<int>(xs,n));}", "Ints.gv"),
            library, pinnedModule, [(0, 0, 2), (2, 2, 2)]);
        Compare(new SourceText("namespace App;import Lists;private record Row{int key;int hidden;}" +
            "public int main(int n){var xs=Append(Append(Row[](),Row(n,7)),Row(n+2,9));" +
            "return Count(Keep<Row>(xs,n));}", "Rows.gv"),
            library, pinnedModule, [(0, 0, 2), (2, 2, 2)]);
        Compare(new SourceText("namespace App;import Lists;private record Row{int key;int hidden;}" +
            "public int main(int n){var xs=Append(Append(Row[](),Row(n,7)),Row(n+2,9));" +
            "var kept=Keep<Row>(xs,n);if(n>0){return kept[0].key+kept[1].key;}return Count(kept);}",
            "RowValues.gv"), library, pinnedModule, [(0, 0, 2), (2, 6, 2)]);
        Compare(new SourceText("namespace App;import Lists;" +
            "private int item(int x){return -1;}private int result(int x){return -2;}" +
            "public int main(int n){var xs=Append(Append(int[](),n),n+2);" +
            "var ys=Replace<int>(xs,n,5);return ys[0]+ys[1];}", "BothArms.gv"),
            library, pinnedModule, [(0, 10, 2), (2, 6, 2)]);
        Compare(new SourceText("namespace App;import Lists;public int main(int n){" +
            "var ys=Replace<int>(Append(int[](),n),n,1/(n-1));return ys[0];}", "DormantFault.gv"),
            library, pinnedModule, [(0, -1, 1), (1, 1, 1), (2, 2, 1)]);
        Compare(new SourceText("namespace App;import Lists;public int main(int n){" +
            "return Count(Keep<int>(int[](),n));}", "Empty.gv"),
            library, pinnedModule, [(0, 0, 0), (2, 0, 0)]);
        Compare(new SourceText("namespace App;import Lists;" +
            "private int[] Source(int n){var z=0;for(var i=0;i<2;i++){z=z+1;}" +
            "return Append(Append(int[](),n+z),n+2);}" +
            "public int main(int n){return Count(Keep<int>(Source(n),n));}", "Once.gv"),
            library, pinnedModule, [(0, 0, 4), (2, 2, 4)]);

        // A bad unused open body still fails when its module is built.
        var invalid = new SourceText(Library +
            "public T[] Bad<T>(T[] xs){var result=T[]();foreach(var item in xs){xs=Append(xs,item);}" +
            "return result;}", "Bad.gv");
        Refuse(() => GiveModule.Create("Lists", [invalid]), "GV2082", "dormant generic body");
        var unused = GiveModule.Create("Unused", [new SourceText(
            Library.Replace("namespace Lists;", "namespace Unused;", StringComparison.Ordinal)
                .Replace("public ", "private ", StringComparison.Ordinal) +
            "public int Ping(){return 1;}", "Unused.gv")]);
        Check(JsonDocument.Parse(unused.Write()).RootElement.GetProperty("schema").GetString() == "give.module.v29",
            "Dormant guarded helper lost source version");
        var baseFile = new SourceText("namespace Base;public int Id(int n){return n;}", "Base.gv");
        var baseModule = GiveModule.Create("Base", [baseFile]);
        var wrapperFile = new SourceText("namespace Wrapper;import Base;" +
            Library["namespace Lists;".Length..].Replace("public ", "private ", StringComparison.Ordinal) +
            "public int Run(int n){return Count(Keep<int>(Append(int[](),Id(n)),n));}", "Wrapper.gv");
        var wrapper = GiveModule.CreateWithImports("Wrapper", [wrapperFile], [baseModule], new());
        byte[] wrapperBytes = wrapper.Write(), baseBytes = baseModule.Write();
        Check(JsonDocument.Parse(wrapperBytes).RootElement.GetProperty("schema").GetString() == "give.module.v30",
            "Guarded generic dependency version");
        var wrapperApp = new SourceText("namespace App;import Wrapper;public int main(int n){return Run(n);}",
            "WrapperApp.gv");
        byte[] directWrapper = new GivePackage([wrapperApp, wrapperFile, baseFile],
            entries: ["App.main"]).Model.Write();
        byte[] pinnedWrapper = new GivePackage([wrapperApp], modules: [wrapper, baseModule],
            entries: ["App.main"]).Model.Write();
        Check(directWrapper.SequenceEqual(pinnedWrapper), "Guarded dependency changed on pin");
        var linkedWrapper = wrapper.LinkWithImports(SyntaxTree.ParseGiveText(wrapperApp), [baseModule], new()).Plan();
        Check(linkedWrapper.Scalar != null && Equals(ScalarRunner.RunChecked(linkedWrapper.Scalar, 2), 1),
            "Guarded dependency scalar link");
        byte[] oldWrapper = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(wrapperBytes)
            .Replace("give.module.v30", "give.module.v24", StringComparison.Ordinal));
        Refuse(() => GiveModule.ReadMany([(oldWrapper, Hash(oldWrapper)), (baseBytes, Hash(baseBytes))], new()),
            "GV2126", "relabelled guarded dependency");
        var stale = GiveModule.Create("Lists", [new SourceText(Library + "// changed\n", "Lists.gv")]);
        byte[] staleBytes = stale.Write();
        Check(Hash(moduleBytes) != Hash(staleBytes), "Edited library reused old pin");
        Refuse(() => GiveModule.Read(staleBytes, Hash(moduleBytes)), "pin", "stale generic pin");
        Console.WriteLine($"PASS {checks} guarded generic substitutions");
    }
}
