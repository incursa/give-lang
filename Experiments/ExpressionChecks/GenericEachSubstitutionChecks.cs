// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GenericEachSubstitutionChecks
{
    private const string Helpers = """
        public T Id<T>(T x){return x;}
        public T[] One<T>(T x){return Append(T[](),x);}
        public T Last<T>(T[] xs,T seed){T result=seed;foreach(T item in xs){result=Id<T>(item);}return result;}
        public T Aliased<T>(T[] xs,T seed){T result=seed;T[] alias=xs;foreach(T item in alias){result=item;}return result;}
        public T First<T>(T[] xs,T seed){foreach(var item in xs){return Id<T>(item);}return seed;}
        public T[] Copy<T>(T[] xs){T[] result=T[]();foreach(var item in xs){result=Append(result,item);}return result;}
        public int Size<T>(T[] xs){int result=0;foreach(T item in xs){result=result+1;}return result;}
        """;
    private const string Row = "private record Row{int key;int unused;}";
    private const string Shadows = "private record T{int value;}private int item(int x){return -99;}" +
        "private int result(int x){return -98;}private int seed(int x){return -97;}private int xs(int x){return -96;}";
    private const string MainPrefix = """
        namespace App;import Lists;
        private record Row{int key;int unused;}
        private const int Offset=3;
        private int Wrap(int n){return Last<int>(One<int>(n),0);}
        public int main(int n){
            var rows=Append(Append(Row[](),Row(4,5)),Row(n,7));
            var numbers=Append(Append(int[](),n),n+2);
            return
        """;

    public static void Run()
    {
        int checks = 0;
        var library = new SourceText("namespace Lists;" + Helpers, "Lists.gv");
        var bytes = GiveModule.Create("Lists", [library]).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        void Equal(object? actual, int expected, string label)
        {
            if (!Equals(actual, expected)) throw new Exception($"{label}: expected {expected}, got {actual}");
            checks++;
        }
        void Compare(string expression, Func<int,int> oracle)
        {
            var client = new SourceText(MainPrefix + " " + expression + ";}" + Shadows, "App.gv");
            var direct = new GivePackage([client, library], entries: ["App.main"]).Model.Write();
            var sealedBytes = new GivePackage([client], modules: [module], entries: ["App.main"]).Model.Write();
            if (!direct.SequenceEqual(sealedBytes)) throw new Exception("Pinned generic shape changed: " + expression);
            checks++;
            var local = new SourceText(client.Text.Replace("namespace App;import Lists;", "namespace App;" + Helpers.Replace("public ", "private ", StringComparison.Ordinal)).Replace(Shadows, "", StringComparison.Ordinal), "Local.gv");
            var binding = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(local));
            var scalar = binding.Scalar ?? throw new Exception(string.Join(" ", binding.Diagnostics));
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var runner = new EntryRunner(EntryPackage.Read(sealedBytes).Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            for (int n = 0; n < 3; n++)
            {
                int expected = oracle(n);
                Equal(ScalarRunner.RunChecked(scalar, n), expected, expression + " scalar checked");
                Equal(ScalarRunner.Run(scalar, n), expected, expression + " scalar guided");
                Equal(runner.RunChecked([n]), expected, expression + " package checked");
                Equal(runner.Run([n]), expected, expression + " package guided");
            }
        }
        Compare("Last<Row>(rows,Row(0,0)).key", n => n);
        Compare("First<Row>(rows,Row(0,0)).key", _ => 4);
        Compare("Copy<Row>(rows)[1].key", n => n);
        Compare("Size<Row>(rows)", _ => 2);
        Compare("Last<int>(numbers,0)", n => n + 2);
        Compare("Aliased<int>(numbers,0)", n => n + 2);
        Compare("Aliased<Row>(rows,Row(0,0)).key", n => n);
        Compare("First<int>(numbers,0)", n => n);
        Compare("Copy<int>(numbers)[0]", n => n);
        Compare("Size<int>(numbers)", _ => 2);
        Compare("Size<Row>(rows)+Offset", _ => 5);
        Compare("Wrap(n)", n => n);

        // A consumer's same-spelled private operation cannot become the
        // imported template's Append after its foreach step is lifted.
        var shadow = new SourceText("namespace App;import Lists;" +
            "private int[] Append(int[] a,int x){return a;}" +
            "public int main(int n){return Copy<int>(One<int>(n))[0];}", "Shadow.gv");
        foreach (var package in new[] { new GivePackage([shadow, library]),
                     new GivePackage([shadow], modules: [module]) })
        {
            var runner = new EntryRunner(package.Model.Link(["App.main"], [])["App.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            Equal(runner.RunChecked([42]), 42, "shadowed Append checked");
            Equal(runner.Run([42]), 42, "shadowed Append guided");
        }

        // The generic declaration is checked even before any closed call.
        void Refuse(string helper, string code)
        {
            var file = new SourceText("namespace App;" + helper + "public int main(int n){return n;}", "Bad.gv");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(file));
            if (analysis.Scalar != null || !analysis.Diagnostics.Any(d => d.Code == code))
                throw new Exception($"Expected {code}: {helper} => {string.Join(" ", analysis.Diagnostics)}");
            checks++;
            try { _ = new GivePackage([file], entries: ["App.main"]); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal)) { checks++; return; }
            throw new Exception("Invalid generic helper was packaged: " + helper);
        }
        Refuse("private T[] Bad<T>(T[] xs){T[] result=T[]();T[] alias=xs;foreach(T item in alias){alias=Append(alias,item);}return alias;}", "GV2082");
        Refuse("private T Last<T>(T[] xs,T seed){T result=seed;foreach(int item in xs){result=seed;}return result;}", "GV2082");
        Refuse("private T Last<T>(T[] xs,T seed){T result=seed;foreach(T item in xs){result=item;}return seed;}", "GV2082");
        var badCall = new SourceText("namespace App;" + Row + Helpers.Replace("public ", "private ", StringComparison.Ordinal) +
            "public int main(int n){return Last<int>(Append(Row[](),Row(n,1)),0);}", "Wrong.gv");
        var bad = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(badCall));
        if (bad.Scalar != null || !bad.Diagnostics.Any(d => d.Code == "MS3058"))
            throw new Exception("Cross-nominal generic call accepted: " + string.Join(" ", bad.Diagnostics));
        checks++;
        try { _ = new GivePackage([badCall], entries: ["App.main"]); }
        catch (InvalidDataException error) when (error.Message.Contains("MS3058", StringComparison.Ordinal))
        {
            checks++;
            Console.WriteLine($"PASS {checks} generic foreach substitutions");
            return;
        }
        throw new Exception("Cross-nominal call packaged");
    }
}
