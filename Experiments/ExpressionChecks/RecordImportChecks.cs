// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Give.Compiler;
using Give.Computation;
using Give.MapExecution;

internal static class RecordImportChecks
{
    private const string Main = "Client.main";
    private const string Library = """
        namespace Lib;
        public record Pair{int first;int second;requires Good;}
        private bool Good(int first,int second){return first>0;}
        public Pair Build(int n){return Pair(n,6/(n-1));}
        """;

    private static readonly int[] Inputs = [0, 1, 2, -1];

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static void Run()
    {
        var contract = ScalarFailure.Contract;
        Check("return Build(n).first;", [contract, 1, 2, contract]);
        Check("return Attempt(Build(n)).error;", [4, 2, 0, 4]);
        Check("PairResult r=Attempt(Build(n));return if(r.ok){r.value.second}else{0-r.error};", [-4, -2, 6, -4]);
        Check("return Attempt(Build(n)).value.first;", [contract, contract, 2, contract]);
        Check("return Recover(Build(n),Build(3)).first;", [3, 3, 2, 3]);
        Check("return Attempt(Recover(Build(n),Build(1))).error;", [2, 2, 0, 2]);
        Check("return Require(n!=0,Build(n)).first;", [contract, 1, 2, contract]);
        Check("return Attempt(Require(n>1,Build(n))).error;", [4, 4, 0, 4]);
        Check("return Attempt(Require(1/n,Build(n))).error;", [2, 2, 4, 4]);
        Check("return Attempt(Get(n)).error;", [4, 2, 0, 4],
            extra: "public record Box{Pair p;int spare;}public Box Get(int n){return Box(Build(n),4);}");
        Check("return Resolve(Attempt(Build(n)),Good,Bad);", [-4, -2, 2, -4],
            helpers: "private int Good(Pair v){return v.first;}private int Bad(int e){return 0-e;}");
        Check("return Read(Attempt(Build(n)));", [-4, -2, 2, -4],
            helpers: "private int Read(PairResult r){return if(r.ok){r.value.first}else{0-r.error};}");
        Check("return Attempt(Build(n)).error+Call(n);", [8, 4, 0, 8],
            extra: "public int Call(int n){return Attempt(Build(n)).error;}");
        Check("return Attempt(Build(n)).error+Mark(n);", [4, 3, 2, 3],
            extra: "private record PairResult{int value;}public int Mark(int n){return PairResult(n).value;}");
        PrivateLabels();
        HistoricalModule();
        Guard();
        Console.WriteLine("PASS imported record recovery, guards, private names, old module and linked plan");
    }

    private static GiveModule Pin(SourceText file)
    {
        byte[] bytes = GiveModule.Create("Lib", [file]).Write();
        return GiveModule.Read(bytes, Hash(bytes));
    }

    private static void Check(string body, object[] answers, string extra = "", string helpers = "")
    {
        SourceText lib = new(Library + extra, "Lib.gv");
        SourceText client = new("namespace Client;import Lib;" + helpers + "public int main(int n){" + body + "}", "Client.gv");
        var pin = Pin(lib);
        var bound = pin.Link(SyntaxTree.ParseGiveText(client));
        var plan = bound.Plan().Scalar ?? throw new Exception(body + "\n" + string.Join("\n", bound.Diagnostics));
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
        var source = new GivePackage([lib, client], entries: [Main]).Model.Write();
        var wire = new GivePackage([client], modules: [pin], entries: [Main]).Model.Write();
        if (!source.SequenceEqual(wire)) throw new Exception("Changed package: " + body);
        var linked = EntryPackage.Read(wire);
        var normal = Runner(linked);
        var specialized = Runner(EntryPackage.Read(GiveSpecialization.Apply(linked).Write()));
        foreach ((int n, object expected) in Inputs.Zip(answers))
        {
            Expect(() => ScalarRunner.RunChecked(scalar, n));
            Expect(() => ScalarRunner.Run(scalar, n));
            foreach (var runner in new[] { normal, specialized })
            {
                Expect(() => runner.RunChecked([n]));
                Expect(() => runner.Run([n]));
            }

            void Expect(Func<object> evaluate)
            {
                object actual;
                try { actual = evaluate(); }
                catch (Exception ex) when (ScalarRunner.Classify(ex) is { } code) { actual = code; }
                if (!expected.Equals(actual)) throw new Exception($"{body} at {n}: expected {expected}, got {actual}");
            }
        }
    }

    private static EntryRunner Runner(EntryPackage package, string route = Main) =>
        new(package.Link([route], [])[route], (_, _) => throw new Exception("Unexpected host"));

    private static void PrivateLabels()
    {
        SourceText client = new("""
            namespace Client;import Lib;
            private int Read(PairResult r){return r.error;}
            public int main(int n){return Read(Attempt(Build(n)))+Mark(n);}
            """, "Client.gv");
        GivePackage? previous = null;
        foreach (string extra in new[] {
            "public int Mark(int n){return n;}",
            "private record PairResult{int k;}public int Mark(int n){return PairResult(n).k;}",
            "private record _Outcome1{int k;}private record PairResult{int k;}" +
            "public int Mark(int n){return PairResult(_Outcome1(n).k).k;}",
            "public int Mark(int n){return n;}"
        })
        {
            SourceText lib = new(Library + extra, "Lib.gv");
            previous = new GivePackage([lib, client], previous: previous, entries: [Main]);
            var fresh = new GivePackage([lib, client], entries: [Main]).Model.Write();
            var pinned = new GivePackage([client], modules: [Pin(lib)], entries: [Main]).Model.Write();
            if (!fresh.SequenceEqual(previous.Model.Write()) || !fresh.SequenceEqual(pinned))
                throw new Exception("Stale result identity: " + extra);
            var run = Runner(EntryPackage.Read(fresh));
            if (run.RunChecked([1]) is not 3 || run.Run([0]) is not 4) throw new Exception("Incorrect result alias");
        }

        // The retained resolver previously accepted a local with this name.
        var local = new SourceText("namespace Client;import Lib;public int main(int n){int PairResult=7;return PairResult;}", "Client.gv");
        var package = new GivePackage([new(Library, "Lib.gv"), local], entries: [Main]);
        if (Runner(package.Model).Run([0]) is not 7) throw new Exception("Unrelated local was captured");
    }

    private static void HistoricalModule()
    {
        // Keep the b100aeb module pin. The linked plan uses the Give
        // schema and includes the final LF from the command line.
        const string digest = "fc7ec53115d20d538b1dd92ec316f70aaaf25412c0dd7d8169701565ebe8f617";
        const string source = "namespace Prices;private record Pair{int a;int b;}public int Inspect(int n){return Attempt(Pair(7,8/n)).error+Recover(Pair(7,8/n),Pair(4,5)).a;}";
        var bytes = GiveModule.Create("Prices", [new SourceText(source, "Api.gv")]).Write();
        if (Hash(bytes) != digest) throw new Exception("Changed give.module.v4");
        var pin = GiveModule.Read(bytes, digest);
        SourceText consumer = new("namespace Buyer;import Prices;public int main(int n){return Inspect(n);}", "Buyer.gv");
        var plan = pin.Link(SyntaxTree.ParseGiveText(consumer)).Plan().Scalar!;
        if (Hash(Encoding.UTF8.GetBytes(plan.Write() + "\n")) != "2be0e0549122fa65471de80fa9d319dd4883506041fc28271d0368b8e31d7ecf")
            throw new Exception("Changed linked give.scalar.v5");
        const string root = "Buyer.main";
        var package = EntryPackage.Read(new GivePackage([consumer], modules: [pin], entries: [root]).Model.Write());
        var runner = Runner(package, root);
        if (package.Version != EntryPackage.RecoverySchema || runner.RunChecked([0]) is not 6 || runner.Run([2]) is not 7)
            throw new Exception("Expected retained recovery on the original pin");
    }

    private static void Guard()
    {
        const string prefix = "namespace Client;read int Read();private record R{int first;int second;}";
        var file = new SourceText(prefix +
            "public int main(int n){var x=Read();return Attempt(Require(n>0,R(7,x))).error;}", "Client.gv");
        var pin = new HostBinding(new("host.Client.Read", [], "int", Effect.Read));
        var entry = new GivePackage([file], entries: [Main]).Model.Link([Main], [pin])[Main];
        foreach (bool prepared in new[] { false, true })
        {
            int calls = 0;
            var fail = new OverflowException("host");
            var runner = new EntryRunner(entry, (_, _) => { calls++; throw fail; });
            object Run(int n) => prepared ? runner.Run([n]) : runner.RunChecked([n]);
            if (Run(0) is not 4 || calls != 0) throw new Exception("Denied guard read a field");
            try { Run(1); }
            catch (Exception ex) when (ReferenceEquals(ex, fail) && calls == 1) { continue; }
            throw new Exception("Host fault became a record outcome");
        }

        foreach (var expr in new[] { "Require(0,R(7,Read())).first", "Require(Read(),R(7,1)).first" })
        {
            var invalid = new SourceText(prefix + "public int main(){return " + expr + ";}", "Client.gv");
            try { _ = new GivePackage([invalid], entries: [Main]); }
            catch (InvalidDataException e) when (e.Message.Contains("GV4003", StringComparison.Ordinal)) { continue; }
            throw new Exception("Admitted a private effect: " + expr);
        }
    }
}
