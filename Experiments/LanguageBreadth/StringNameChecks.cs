// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Pre-alias artifacts and consumers from 0feab4a. Reproduce the exact bytes
// from the original source (including LF), then read using the original pin.
// Rehashing the candidate as its own expected value would hide incompatibility.
internal static class StringNameChecks
{
    private static void Require(bool ok, string context)
    {
        if (!ok) throw new Exception("string name compatibility: " + context);
    }

    private static SyntaxTree Parse(string source) => SyntaxTree.ParseGiveText(new(source, "case.gv"));

    private static void Evaluate(GiveBinding binding, int expected)
    {
        var result = binding.Plan();
        var plan = result.Scalar ?? throw new Exception(string.Join(", ", result.Diagnostics));
        Require(ScalarRunner.Run(plan, 41).Equals(expected) &&
            ScalarRunner.RunChecked(plan, 41).Equals(expected), "scalar result");
    }

    private static void Legacy(string source, string pin, string expression = "Increment(n)", int expected = 42)
    {
        source += "\n";
        var bytes = GiveModule.Create("Legacy", Parse(source)).Write();
        var module = GiveModule.Read(bytes, pin);
        Require(module.Write().SequenceEqual(bytes), "round trip " + source);
        var header = source.StartsWith("namespace", StringComparison.Ordinal) ?
            "namespace Client; import Legacy; public " : "";
        Evaluate(module.Link(Parse(header + "int main(int n){return " + expression + ";}")), expected);
    }

    private static GiveModule Pack(string name, params SourceText[] files)
    {
        var bytes = GiveModule.Create(name, [..files]).Write();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return GiveModule.Read(bytes, hash);
    }

    internal static void Test()
    {
        Legacy("namespace Legacy; public int Increment(int string){return string+1;}",
            "fac1372cfde937bb8986f4449f8103a2804cafa69a88d4ba40a1985286043412");
        Legacy("namespace Legacy; public int Increment(int n){var string=n;return string+1;}",
            "8606153c0e618094c0339c848e2240ad1f7d7c6525d665b4164e2aceda2d740e");
        Legacy("namespace Legacy; public record Label {int string;} public int Increment(int n){return Label(n).string+1;}",
            "50418bf46bfc3ddeb486738c076d67b861ea844afae98f822fb0762582732280");
        Legacy("namespace Legacy; public int string(int n){return n+1;}",
            "fca515e7bd34332dbf4f4c7ba636edb618bb0f9a28e310bd3f31fcd29b1c4047", "string(n)");
        Legacy("namespace Legacy; private int string(int n){return n+1;} public int Increment(int n){return string(n);}",
            "bef845398acb6d8656b5d32c597d680b3b56c039c05f40c1ad706440e3713b17");
        Legacy("namespace Legacy; public record X { int n; operation int string(){return self.n;} } public int Increment(int n){return X(n).string()+1;}",
            "0edc300a9805f9a9961bff512b6fc221fefbb2b5dafc3f3b7a899bd4c7f93820");
        Legacy("namespace Legacy; public record string {int n;} public int Increment(int n){return string(n).n+1;}",
            "c72e5f1cfcd44ade1e599da05f3a1229bfa282af2a1104d38e8ac9a8c15eee38");
        Legacy("namespace Legacy; public record string {int n;} public string New(int n){return string(n);}",
            "9136bd8a8ed01350155c26f959881de6a5dcb7b0d4794ef9948f94a6e8d5585c", "New(n).n", 41);
        Legacy("int Increment(int string){return string+1;}",
            "7a09c193945a798ed2ade0cbf64b77e2d4bd9a5001738aaf595e84868a4564ca");
        Legacy("int Increment(int n){var string=n; return string+1;}",
            "ccff9fc3b30224092cbbecf1bbd6f63d822efccd538ad60273d753d388f07a28");
        Legacy("namespace Legacy; public int Increment(int n){return n+1;}",
            "f55b93358523489b44d79982b389d85cbf8d1efc710ffeb1e662b0ff64748bb3");

        var declaration = new SourceText("namespace Domain; public record string { int n; }", "value.gv");
        var factory = new SourceText("namespace Domain; public string Make(int n){return string(n);}", "factory.gv");
        var domain = Pack("Domain", factory, declaration);
        Require(Pack("Domain", declaration, factory).Write().SequenceEqual(domain.Write()), "file order");
        var names = Pack("Labels", new SourceText("namespace Labels; public string Label(string s){return s;}"));
        var consumer = Parse("""
            namespace App; import Domain; import Labels;
            public int main(int n){ return Extract(Make(n)) + Length(Label("x")); }
            int Extract(string x){return x.n;}
            """);
        Evaluate(GiveModule.Link(consumer, [domain, names]), 42);
        Evaluate(GiveModule.Link(consumer, [names, domain]), 42);
        var package = new GivePackage([consumer.SourceText], modules: [domain, names]);
        var model = EntryPackage.Read(package.Model.Write());
        var runner = new EntryRunner(model.Link(["App.main"], [])["App.main"],
            (_, _) => throw new Exception("unexpected provider"));
        Require(runner.Run([41]) is 42 && runner.RunChecked([41]) is 42, "retained call");

        var hidden = Pack("Hidden", new SourceText("""
            namespace Hidden;
            private string string(string s){return s;}
            public string Echo(string s){return string(s);}
            """));
        Evaluate(hidden.Link(Parse("""
            namespace Client; import Hidden;
            public int main(int n){return n + Length(Echo("!"));}
            """)), 42);
        var privateType = Pack("Boxed", new SourceText("""
            namespace Boxed; private record string { int n; }
            private string Box(int n){return string(n);}
            public int Read(int n){return Box(n).n;}
            """));
        Evaluate(privateType.Link(Parse("""
            namespace Client; import Boxed;
            string Echo(string s){return s;}
            public int main(int n){return Read(n) + Length(Echo("!"));}
            """)), 42);

        // The primitive spelling text is always available, even in a scope
        // where string means a record. A real type mismatch must still fail.
        var invalid = Parse("namespace Client; import Domain; public text main(int n){return Make(n);}");
        Require(domain.Link(invalid).Diagnostics.Any(d => d.Code == "MS5109"), "implicit record to text");
        Console.WriteLine("PASS 11 pre-alias pins, private names, split declarations, sibling imports and retained calls");
    }
}
