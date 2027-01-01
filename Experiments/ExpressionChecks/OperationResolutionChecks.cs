// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class OperationResolutionChecks
{
    private const string Root = "Client.main";
    private const string Dispatch = """
        namespace Prices;
        private interface Charge {
            int units;
            operation int Total(int fee) requires (0 < fee) default Standard;
        }
        private record Base implements Charge { int units; }
        private record Pro implements Charge { int units; override Total = Discounted; }
        private int Standard(Charge c, int x) { return c.units + x; }
        private int Discounted(Charge c, int x) { return c.units + x/2; }
        private Charge Pick(int n) {
            if (n == 0) { return Base(100); } else { return Pro(100); }
        }
        private int Get(int n) { var c = Pick(n); return c.Total(10); }
        """;
    private const string Work = "public int Work(int n) { return Get(n); }";
    private const string Local = """
        private shape Local { int units; operation Total; }
        private int Total(Local item) { return item.units + 1; }
        """;
    private const string Record = """
        namespace Prices;
        public record Tag {
            int units;
            private operation int Total() { return 100; }
            public operation int Own() { return self.Total(); }
        }
        """;

    public static void Run()
    {
        Constants();
        Names();
        Members();
        Console.WriteLine("PASS private dispatch constants, scoped operation names and member visibility");
    }

    private static SourceText Prices(string source) => new(source, "Prices.gv");
    private static SourceText Client(string expression, string declarations = "") =>
        new("namespace Client; import Prices; " + declarations +
            " public int main(int n) { return " + expression + "; }", "Client.gv");

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Operation resolution failed for " + detail);
    }

    private static GiveModule Reload(SourceText library)
    {
        byte[] bytes = GiveModule.Create("Prices", [library]).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        Check(bytes.SequenceEqual(module.Write()), "module round trip");
        return module;
    }

    private static void Scalar(GiveBinding binding, int expected)
    {
        var plan = binding.Plan();
        var scalar = plan.Scalar ?? throw new Exception(string.Join(" ", plan.Diagnostics));
        var reloaded = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
        Check(ScalarRunner.RunChecked(reloaded, 3).Equals(expected) &&
            ScalarRunner.Run(reloaded, 3).Equals(expected), "scalar " + expected);
    }

    private static void Retained(GivePackage package, int expected)
    {
        var raw = EntryPackage.Read(package.Model.Write());
        foreach (var app in new[] { raw, EntryPackage.Read(GiveSpecialization.Apply(raw).Write()) })
        {
            var runner = new EntryRunner(app.Link([Root], [])[Root], (_, _) => throw new Exception("Unexpected host"));
            Check(runner.RunChecked([3]).Equals(expected) && runner.Run([3]).Equals(expected),
                "retained " + expected);
        }
    }

    private static void Compare(string source, SourceText client, int expected, int? samePackage = null)
    {
        var library = Prices(source);
        var module = Reload(library);
        Retained(new([library, client], entries: [Root]), samePackage ?? expected);
        Retained(new([client], modules: [module], entries: [Root]), expected);
        Scalar(module.Link(SyntaxTree.ParseGiveText(client)), expected);
    }

    private static void Constants()
    {
        // Both a default and an override travel through the same private return port.
        const string source = Dispatch + """
            private const int Saved = Get(0) + Get(1);
            public int Work(int n) { return Saved + n; }
            """;
        Scalar(DataCompiler.BindGive(SyntaxTree.ParseGiveText(Prices(source.Replace("int Work(", "int main(")))), 218);
        var client = Client("Work(n)");
        Compare(source, client, 218);
        var changed = source.Replace("x/2", "x/5");
        Compare(changed, client, 215);
        var previous = new GivePackage([Prices(source), client], entries: [Root]);
        Retained(new([Prices(changed), client], previous, entries: [Root]), 215);
    }

    private static void Names()
    {
        // None of these client declarations owns the library's parameter or local.
        foreach (var declaration in new[] {
            "private int x(int a) { return a; }", "private record c { int a; }",
            "private int fee(int a) { return a; }", "private int Total(int a) { return a; }",
            "private shape Other { int v; operation int x() default G; } private int G(Other t) { return t.v; }"
        })
            Compare(Dispatch + Work, Client("Work(n)", declaration), 105);
    }

    private static void RejectPrivate(Action build)
    {
        try { build(); }
        catch (InvalidDataException e) when (e.Message.Contains("GV4014", StringComparison.Ordinal)) { return; }
        throw new Exception("Expected private member rejection");
    }

    private static void Members()
    {
        // The public member can always call its own private method. Across a
        // module boundary only visible members take priority over a free operation.
        var client = Client("Tag(n).Own() + Tag(n).Total()", Local);
        Compare(Record, client, 104);
        Compare(Record.Replace("private operation", "internal operation"), client, 104, samePackage: 200);
        Compare(Record.Replace("private operation", "public operation"), client, 200);
        Compare(Record, Client("Total(Tag(n))", Local), 4);
        Compare(Record, Client("Tag(n).Total()", """
            private shape Other { int units; operation int Total() default Calculate; }
            private int Calculate(Other t) { return t.units + 2; }
            """), 5);

        // In the declaring namespace an unrelated function still cannot
        // call a private member. An internal one is visible and wins.
        const string local = Record + Local + "public int Work(int n) { return Tag(n).Total(); }";
        Compare(local.Replace("private operation", "internal operation"), Client("Work(n)"), 100);
        RejectPrivate(() => GiveModule.Create("Prices", [Prices(local)]));
        RejectPrivate(() => new GivePackage([Prices(local), Client("Work(n)")], entries: [Root]));

        var call = SyntaxTree.ParseGiveText(Client("Tag(n).Total()"));
        foreach (var access in new[] { "private", "internal" })
        {
            var library = Prices(Record.Replace("private operation", access + " operation"));
            Check(Reload(library).Link(call).Diagnostics.Any(d => d.Code == "GV4014"), access + " member leak");
        }
    }
}
