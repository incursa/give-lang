// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Give.Compiler;
using Give.Computation;
using Give.MapExecution;

internal static class ScalarCaptureChecks
{
    public static void Run()
    {
        const string identity = "private T Id<T>(T x){return x;}public int Read(int n){return Id<int>(n);}";
        const string ordinary = "public int Read(int n){return n+1;}";
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }
        static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        static SourceText File(string name, string code) => new("namespace " + name + ";" + code, name + ".gv");
        GiveModule Load(string name, SourceText file)
        {
            var bytes = GiveModule.Create(name, [file]).Write();
            var module = GiveModule.Read(bytes, Pin(bytes));
            Check(module.Write().SequenceEqual(bytes), "Module changed on reload.");
            return module;
        }
        void Retained(GivePackage package, int expected)
        {
            var plan = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(plan, (_, _) => throw new Exception("Unexpected provider."));
            Check(runner.Run([7]).Equals(expected) && runner.RunChecked([7]).Equals(expected), "Wrong package result.");
        }
        string Scalar(GiveBinding binding, int expected)
        {
            var analysis = binding.Plan();
            var plan = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            Check(ScalarRunner.Run(plan, 7).Equals(expected) && ScalarRunner.RunChecked(plan, 7).Equals(expected),
                "Wrong scalar result.");
            return Pin(Encoding.UTF8.GetBytes(plan.Write()));
        }

        (string Module, string Plan) Example(string body, int expected, string client = "",
            string sibling = "", string call = "Read(n)")
        {
            var kit = File("Kit", body);
            var module = Load("Kit", kit);
            var app = File("App", "import Kit;" + (sibling == "" ? "" : "import Other;") + client +
                "public int main(int n){return " + call + ";}");
            var tree = SyntaxTree.ParseGiveText(app);
            var other = File("Other", sibling);
            ImmutableArray<GiveModule> pins = sibling == "" ? [module] : [module, Load("Other", other)];
            Retained(new GivePackage(sibling == "" ? [app, kit] : [app, kit, other]), expected);
            Retained(new GivePackage([app], modules: pins), expected);
            string plan = Scalar(GiveModule.Link(tree, pins), expected);
            Check(plan == Scalar(pins.Length == 1 ? module.Link(tree) : GiveModule.Link(tree, [.. pins.Reverse()]),
                expected), "Import order changed the image.");
            return (Pin(module.Write()), plan);
        }

        // Keep the .37 module digests and pin the Give plans for both links.
        var clean = Example(identity, 7);
        Check(clean == ("da2537550c5da080a3a46db55a1de9caf416d056c9b8bba89e46c578d198d054",
            "198e18695dc43f2fe6e9fa6c54107d4bcb5b755ffa510a26bf3d3afdf0b58fb3"), "Generic image changed.");
        Check(Example(ordinary, 8) == ("a951fb1edfab494d3982ed0d0104ba7256429202a218b9ce41b973f775340ec0",
            "28bb205c3050ff746a638cc662c7d5dd08a7af3df87845e65c512bd52a705946"), "Ordinary image changed.");

        foreach (string name in new[] { "T", "x" })
        {
            Check(Example(identity, 7, $"private record {name}{{int v;}}") == clean, "Client captured " + name);
            Check(Example(identity, 7, sibling: $"public record {name}{{int v;}}") == clean, "Sibling captured " + name);
            Example(identity, 15, sibling: $"public int {name}(int n){{return n+1;}}", call: $"Read(n)+{name}(n)");
        }
        // Rename the forwarded type argument, formal and use together. The
        // first generated spelling is already occupied by a live function.
        Example("private T Id<T>(T x){return x;}private U Via<U>(U y){return Id<U>(y);}" +
            "public int Read(int n){return Via<int>(n);}", 9,
            "private record U{int x;}private record y{int U;}private int GiveLocal1(int n){return n+2;}",
            "public record T{int v;}public int x(int z){return z;}", "GiveLocal1(x(Read(n)))");

        // A conflict in the defining namespace must still fail before relocation.
        try
        {
            GiveModule.Create("Kit", [File("Kit", "private record T{int v;}" + identity)]);
            throw new Exception("A local type captured the helper.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2085", StringComparison.Ordinal)) { checks++; }
        Console.WriteLine($"Scalar capture passed {checks} checks.");
    }
}
