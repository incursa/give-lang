// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplateLinkSubstitutionChecks
{
    private const string Templates = """
        namespace Toolkit;
        public T Id<T>(T x){return x;}
        public T[] Pair<T>(T x,T y){return Append(Append(T[](),Id<T>(x)),Id<T>(y));}
        public T Tail<T>(T[] xs,T seed){T result=seed;foreach(T item in xs){result=Id<T>(item);}return result;}
        public int Counted<T>(T[] xs){int result=0;foreach(var item in xs){result=result+1;}return result;}
        """;
    private const string ClientHead = """
        namespace Client;import Toolkit;
        private record Item{int key;int hidden;}
        private int[] Append(int[] xs,int n){return xs;}
        private int item(int n){return -99;}
        private int result(int n){return -98;}
        public int main(int n){
        """;

    public static void Run()
    {
        int checks = 0;
        var library = new SourceText(Templates, "Toolkit.gv");
        var bytes = GiveModule.Create("Toolkit", [library]).Write();
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        if (!bytes.SequenceEqual(pin.Write())) throw new Exception("Template pin changed bytes");
        checks++;
        static object Outcome(Func<object> run)
        {
            try { return run(); }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
        }
        void Equal(object actual, object expected, string label)
        {
            if (!Equals(actual, expected)) throw new Exception($"{label}: expected {expected}, got {actual}");
            checks++;
        }
        void Compare(string body, Func<int, object> oracle, Func<int, int> visits)
        {
            var consumer = new SourceText(ClientHead + body + "}", "Client.gv");
            var source = new GivePackage([consumer, library], entries: ["Client.main"]).Model.Write();
            var pinned = new GivePackage([consumer], modules: [pin], entries: ["Client.main"]).Model.Write();
            if (!source.SequenceEqual(pinned)) throw new Exception("Template source/pin package changed: " + body);
            checks++;
            var runner = new EntryRunner(EntryPackage.Read(pinned).Link(["Client.main"], [])["Client.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var linked = GiveModule.Link(SyntaxTree.ParseGiveText(consumer), [pin]).Plan();
            var scalar = linked.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", linked.Diagnostics));
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            for (int n = 0; n < 3; n++)
            {
                object expected = oracle(n);
                foreach (bool package in new[] { false, true })
                foreach (bool guided in new[] { false, true })
                {
                    int seen = 0;
                    var options = new IterationOptions(8, eventInfo =>
                    { if (eventInfo.Phase == IterationPhase.Visit) seen++; });
                    object actual = Outcome(() => package
                        ? guided ? runner.Run([n], default, options) : runner.RunChecked([n], default, options)
                        : guided ? ScalarRunner.Run(scalar, n, default, options) :
                            ScalarRunner.RunChecked(scalar, n, default, options));
                    Equal(actual, expected, body + $" package={package} guided={guided}");
                    Equal(seen, visits(n), body + " visit count");
                }
            }
        }
        Compare("return Id<int>(n);", n => n, _ => 0);
        Compare("return Tail<int>(Pair<int>(n,n+2),0);", n => n + 2, _ => 2);
        Compare("return Counted<int>(Pair<int>(n,n+2));", _ => 2, _ => 2);
        Compare("int sum=0;foreach(int x in Pair<int>(n,n+2)){sum+=x;}return sum;", n => 2*n+2, _ => 2);
        Compare("var xs=Pair<int>(n,n+2);var alias=xs;int sum=0;foreach(var x in alias){sum+=x;}return sum;", n => 2*n+2, _ => 2);
        Compare("var rows=Pair<Item>(Item(1,3),Item(n,4));return Tail<Item>(rows,Item(0,0)).key;", n => n, _ => 2);
        Compare("return Tail<int>(Pair<int>(1/n,5),0);", n => n == 0 ? ScalarFailure.DivisionByZero : 5, n => n == 0 ? 0 : 2);

        // A plain scoped module remains linkable without template relocation.
        var regular = new SourceText("namespace Regular;public int Plus(int x){return x+1;}", "Regular.gv");
        var regularBytes = GiveModule.Create("Regular", [regular]).Write();
        var regularPin = GiveModule.Read(regularBytes, Convert.ToHexStringLower(SHA256.HashData(regularBytes)));
        var ordinary = new SourceText("namespace Client;import Regular;public int main(int n){return Plus(n);}", "Ordinary.gv");
        var normal = GiveModule.Link(SyntaxTree.ParseGiveText(ordinary), [regularPin]).Plan();
        if (normal.Scalar is not { } regularScalar) throw new Exception(string.Join(" ", normal.Diagnostics));
        Equal(ScalarRunner.RunChecked(regularScalar, 7), 8, "regular pin");
        Equal(ScalarRunner.Run(regularScalar, 7), 8, "regular guided pin");

        var mixed = new SourceText("namespace Client;import Toolkit;import Regular;" +
            "public int main(int n){return Id<int>(Plus(n));}", "Mixed.gv");
        var mixedSource = new GivePackage([mixed, library, regular], entries: ["Client.main"]).Model.Write();
        foreach (var order in new[] { new[] { pin, regularPin }, new[] { regularPin, pin } })
        {
            var mixedPinned = new GivePackage([mixed], modules: [.. order], entries: ["Client.main"]).Model.Write();
            if (!mixedSource.SequenceEqual(mixedPinned)) throw new Exception("Mixed pin order changed package");
            var mixedPlan = GiveModule.Link(SyntaxTree.ParseGiveText(mixed), [.. order]).Plan();
            if (mixedPlan.Scalar is not { } plan ||
                !Equals(ScalarRunner.RunChecked(plan, 7), 8) ||
                !Equals(ScalarRunner.Run(plan, 7), 8))
                throw new Exception("Mixed regular and template pin changed scalar");
            checks++;
        }

        var hiddenSource = new SourceText("namespace Regular;private int Hidden(int n){return n+1;}" +
            "public int Public(int n){return Hidden(n);}", "Hidden.gv");
        var hiddenBytes = GiveModule.Create("Regular", [hiddenSource]).Write();
        var hiddenPin = GiveModule.Read(hiddenBytes, Convert.ToHexStringLower(SHA256.HashData(hiddenBytes)));
        var hiddenClient = new SourceText("namespace Client;import Regular;public int main(int n){return Hidden(n);}", "HiddenClient.gv");
        bool hiddenRejected = false;
        try
        {
            var hiddenLink = GiveModule.Link(SyntaxTree.ParseGiveText(hiddenClient), [hiddenPin]).Plan();
            hiddenRejected = hiddenLink.Diagnostics.Any(d => d.Code == "MS5106");
        }
        catch (InvalidDataException error) when (error.Message.Contains("MS5106", StringComparison.Ordinal))
        { hiddenRejected = true; }
        if (!hiddenRejected) throw new Exception("Linked a private helper");
        checks++;
        var conflict = new SourceText(ClientHead.Replace("public int main", "private int Id(int x){return x;}public int main") +
            "return Id<int>(n);}", "Conflict.gv");
        try { _ = new GivePackage([conflict], modules: [pin], entries: ["Client.main"]); }
        catch (InvalidDataException error) when (error.Message.Contains("GV2086", StringComparison.Ordinal))
        { checks++; Console.WriteLine($"PASS {checks} standalone template link substitutions"); return; }
        throw new Exception("Accepted colliding template declaration");
    }
}
