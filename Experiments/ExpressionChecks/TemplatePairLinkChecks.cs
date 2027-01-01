// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class TemplatePairLinkChecks
{
    private const string Library = """
        namespace Data;
        public record Pair<A,B>{A key;B value;}
        public B Pick<A,B>(Pair<A,B> p){return p.value;}
        public record Rows<K,V>{K[] keys;V[] values;}
        public Rows<K,V> Empty<K,V>(){return Rows<K,V>(K[](),V[]());}
        public Rows<K,V> Add<K,V>(Rows<K,V> r,K key,V value){return Rows<K,V>(Append(r.keys,key),Append(r.values,value));}
        public V FirstValue<K,V>(Rows<K,V> r){return r.values[0];}
        public int Size<K,V>(Rows<K,V> r){return Count(r.values);}
        """;
    private const string Head = """
        namespace Client;import Data;
        private record Item{int n;}
        private int key(int x){return -99;}
        public int main(int n){return
        """;

    public static void Run()
    {
        int checks = 0;
        var library = new SourceText(Library, "Data.gv");
        var wire = GiveModule.Create("Data", [library]).Write();
        var pin = GiveModule.Read(wire, Convert.ToHexStringLower(SHA256.HashData(wire)));
        if (!wire.SequenceEqual(pin.Write())) throw new Exception("Pair template pin changed bytes");
        checks++;
        static object Outcome(Func<object> run)
        {
            try { return run(); }
            catch (Exception error) when (ScalarRunner.Classify(error) is { } fault) { return fault; }
        }
        void Compare(string expression, Func<int, object> expected)
        {
            var client = new SourceText(Head + " " + expression + ";}", "Client.gv");
            var source = new GivePackage([client, library], entries: ["Client.main"]).Model.Write();
            var sealedBytes = new GivePackage([client], modules: [pin], entries: ["Client.main"]).Model.Write();
            if (!source.SequenceEqual(sealedBytes)) throw new Exception("Pair source/pin package changed");
            checks++;
            var runner = new EntryRunner(EntryPackage.Read(sealedBytes).Link(["Client.main"], [])["Client.main"],
                (_, _) => throw new Exception("Unexpected host call"));
            var linked = GiveModule.Link(SyntaxTree.ParseGiveText(client), [pin]).Plan();
            var scalar = linked.Scalar ?? throw new Exception(expression + " " + string.Join(" ", linked.Diagnostics));
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            for (int n = 0; n < 3; n++)
            foreach (bool guided in new[] { false, true })
            {
                var actual = Outcome(() => guided ? ScalarRunner.Run(scalar, n) : ScalarRunner.RunChecked(scalar, n));
                var packaged = Outcome(() => guided ? runner.Run([n]) : runner.RunChecked([n]));
                if (!Equals(actual, expected(n)) || !Equals(actual, packaged))
                    throw new Exception($"{expression} at {n}: {actual}/{packaged}, expected {expected(n)}");
                checks++;
            }
        }
        Compare("Pick<int,int>(Pair<int,int>(3,n))", n => n);
        Compare("Pick<int,Item>(Pair<int,Item>(3,Item(n))).n", n => n);
        Compare("FirstValue<int,Item>(Add<int,Item>(Empty<int,Item>(),3,Item(n))).n", n => n);
        Compare("FirstValue<Item,int>(Add<Item,int>(Empty<Item,int>(),Item(3),n))", n => n);
        Compare("Size<int,Item>(Add<int,Item>(Empty<int,Item>(),3,Item(n)))", _ => 1);
        Compare("FirstValue<int,int>(Empty<int,int>())", _ => ScalarFailure.Bounds);
        // A private generic declaration cannot become a public template.
        var denied = Library.Replace("public record Pair<A,B>", "private record Pair<A,B>", StringComparison.Ordinal);
        bool unpublished = false;
        try { _ = GiveModule.Create("Data", [new SourceText(denied, "Denied.gv")]); }
        catch (InvalidDataException) { unpublished = true; }
        if (!unpublished) throw new Exception("Published a private pair type");
        checks++;
        // A private field can be used by its owner's public Pick operation,
        // but a consumer cannot project it directly through a pin.
        var privateFields = new SourceText(Library.Replace("B value;", "private B value;", StringComparison.Ordinal) +
            "public Pair<A,B> Make<A,B>(A a,B b){return Pair<A,B>(a,b);}", "PrivateField.gv");
        var privateWire = GiveModule.Create("Data", [privateFields]).Write();
        var privatePin = GiveModule.Read(privateWire, Convert.ToHexStringLower(SHA256.HashData(privateWire)));
        var probe = new SourceText("namespace Client;import Data;public int main(int n){" +
            "var pair=Make<int,int>(3,n);return pair.value;}", "PrivateClient.gv");
        bool privateDenied = false;
        try { _ = new GivePackage([probe], modules: [privatePin], entries: ["Client.main"]); }
        catch (InvalidDataException error) { privateDenied = error.Message.Contains("GV2090", StringComparison.Ordinal); }
        if (!privateDenied) throw new Exception("Projected a private pair field");
        checks++;
        var publicClient = new SourceText("namespace Client;import Data;public int main(int n){" +
            "return Pick<int,int>(Make<int,int>(3,n));}", "PublicClient.gv");
        var publicLink = GiveModule.Link(SyntaxTree.ParseGiveText(publicClient), [privatePin]).Plan();
        if (publicLink.Scalar is not { } publicScalar ||
            !Equals(ScalarRunner.RunChecked(publicScalar, 7), 7))
            throw new Exception("Owner operation lost private pair field");
        checks++;
        Console.WriteLine($"PASS {checks} pair-template link substitutions");
    }
}
