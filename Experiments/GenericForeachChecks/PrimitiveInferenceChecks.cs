// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PrimitiveInferenceChecks
{
    private const string Id = "private T Id<T>(T v){return v;}";

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            ++checks;
        }
        void Reject(Action action, string code)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(code, StringComparison.Ordinal))
            {
                ++checks;
                return;
            }
            throw new Exception("Expected " + code);
        }
        static string Hash(byte[] wire) => Convert.ToHexStringLower(SHA256.HashData(wire));
        static GiveModule Pin(SourceText source)
        {
            var wire = GiveModule.Create("Kit", [source]).Write();
            return GiveModule.Read(wire, Hash(wire));
        }
        static SourceText Library(string type) => new($"namespace Kit;public {type} Make(int n){{return " +
            (type == "bit" ? "n[0]" : $"({type})n") + ";}", "Kit.gv");
        static SourceText App(string body) => new("namespace App;import Kit;" + Id +
            "public int main(int n){" + body + "}", "App.gv");
        static TextSpan At(SourceText file) => new(file.Text.LastIndexOf("Id(", StringComparison.Ordinal), 2);
        void Inspect(GivePackage package, SourceText file, string type)
        {
            var at = At(file);
            Check(package.SourceTree(file.Path)!.ToFullString() == file.Text &&
                package.InferredArgumentAt(file.Path, at) == type &&
                package.InferredArgumentAt(file.Path, new(at.Start, 3)) == null, "Bad source evidence for " + type);
        }
        void Retained(GivePackage package, int expected)
        {
            var entry = package.Model.Link(["App.main"], [])["App.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host call."));
            Check(runner.Run([7]).Equals(expected) && runner.RunChecked([7]).Equals(expected), "Retained result.");
        }
        string Scalar(GiveBinding binding, int expected)
        {
            var result = binding.Plan();
            var plan = result.Scalar ?? throw new Exception(string.Join("\n", result.Diagnostics));
            Check(ScalarRunner.Run(plan, 7).Equals(expected) && ScalarRunner.RunChecked(plan, 7).Equals(expected),
                "Scalar result.");
            return plan.Write();
        }

        // Keep the caller and token positions identical while replacing the declaration that supplies evidence.
        var caller = App("return (int)Id(Make(n));");
        GivePackage? previous = null, previousPin = null;
        foreach (string type in new[] { "char", "bit", "sbyte", "short", "ushort", "uint", "ulong", "byte" })
        {
            int expected = type == "bit" ? 1 : 7;
            var source = Library(type);
            var module = Pin(source);
            var annotated = App($"return (int)Id<{type}>(Make(n));");
            var baseline = new GivePackage([annotated], modules: [module]);
            var cold = new GivePackage([caller, source], entries: ["App.main"]);
            previous = new GivePackage([source, caller], previous, entries: ["App.main"]);
            previousPin = new GivePackage([caller], previousPin, modules: [module]);
            foreach (var package in new[] { cold, previous, previousPin })
            {
                Inspect(package, caller, type);
                Check(package.Model.Write().SequenceEqual(baseline.Model.Write()), "Changed retained image for " + type);
            }
            Retained(previousPin, expected);
            var linked = module.Link(SyntaxTree.ParseGiveText(caller));
            Check(linked.InferredArguments.GetValueOrDefault(At(caller)) == type &&
                Scalar(linked, expected) == Scalar(module.Link(SyntaxTree.ParseGiveText(annotated)), expected),
                "Changed scalar image for " + type);
        }

        // Compare against the ordinary binder before asking inference to specialize the local.
        var kit = Library("byte");
        var pin = Pin(kit);
        GivePackage? warm = null;
        foreach (var (operand, expected) in new[] { ("(byte)n", 7), ("(char)n", 7), ("n[0]", 1),
            ("'a'", 97), ("3U", 3), ("4UL", 4), ("\"cat\"[0]", 99), ("~n[0]", 0),
            ("(byte)n << 1", 14), ("(byte)n + (byte)n", 14), ("Make(n)", 7) })
        {
            string body = "var alias=" + operand + ";return (int)";
            var ordinary = App(body + "alias;");
            var file = App(body + "Id(alias);");
            var type = new GivePackage([ordinary], modules: [pin]).LocalTypeAt(ordinary.Path,
                new(ordinary.Text.IndexOf("alias", StringComparison.Ordinal), 5)) ??
                throw new Exception("Missing ordinary operand type for " + operand);
            warm = new GivePackage([file], warm, modules: [pin]);
            Inspect(warm, file, type);
            var cold = new GivePackage([file], modules: [pin]);
            var original = new GivePackage([App(body + $"Id<{type}>(alias);")], modules: [pin]);
            Check(cold.Model.Write().SequenceEqual(warm.Model.Write()) &&
                cold.Model.Write().SequenceEqual(original.Model.Write()), "Stale argument for " + operand);
            Retained(warm, expected);
        }

        // A sibling declaration in this namespace blocks evidence. A different namespace cannot capture it.
        static SourceText Peer(string ns, string name) => new($"namespace {ns};private record {name}{{int v;}}" +
            "public int Other(int n){return n;}", "Sibling.gv");
        var unrelated = Peer("App", "char");
        var before = new GivePackage([unrelated, caller], modules: [pin]);
        Inspect(before, caller, "byte");
        var shadow = Peer("App", "byte");
        Reject(() => new GivePackage([caller, shadow], before, modules: [pin]), "GV2084");
        Reject(() => new GivePackage([shadow, caller, kit]), "GV2084");
        Inspect(new GivePackage([caller, Peer("Other", "byte")], before, modules: [pin]), caller, "byte");
        Inspect(before, caller, "byte");

        var sameName = new SourceText("namespace App;import Kit;" + Id + "private int byte(int n){return n;}" +
            "public int main(int n){var x=Make(n);return (int)Id(x);}", caller.Path);
        Inspect(new GivePackage([sameName], modules: [pin]), sameName, "byte");
        Inspect(new GivePackage([kit, sameName]), sameName, "byte");
        Scalar(pin.Link(SyntaxTree.ParseGiveText(sameName)), 7);

        var nominal = new SourceText("namespace Kit;public record byte{int v;}" +
            "public byte Make(int n){return byte(n);}", kit.Path);
        var foreign = Pin(nominal);
        var field = App("return Id(Make(n)).v;");
        // The inferred name remains byte, but only the earlier primitive can be cast.
        Reject(() => new GivePackage([caller, nominal], previous), "GV2071");
        var imported = new GivePackage([field], previousPin, modules: [foreign]);
        Inspect(imported, field, "byte");
        Retained(imported, 7);
        Check(imported.Model.Write().SequenceEqual(new GivePackage([field, nominal]).Model.Write()),
            "Warm substitution lost record byte.");
        var invalid = foreign.Link(SyntaxTree.ParseGiveText(field));
        Check(invalid.Diagnostics.Any(d => d.Code == "GV2084" && d.Span == At(field)) &&
            invalid.InferredArguments.IsEmpty, "Foreign byte was treated as a primitive.");
        var dormant = new SourceText("namespace App;import Kit;" + Id +
            "private int Unused(int n){return Id(Make(n)).v;}public int main(int n){return n;}", caller.Path);
        Retained(new GivePackage([dormant], modules: [foreign]), 7);
        var hidden = new SourceText("namespace Kit;private record byte{int v;}" +
            "private byte Hidden(int n){return byte(n);}public int Read(int n){return n;}", kit.Path);
        var hiddenPin = Pin(hidden);
        var visible = App("return (int)Id((byte)n);");
        Inspect(new GivePackage([visible], modules: [hiddenPin]), visible, "byte");
        Scalar(hiddenPin.Link(SyntaxTree.ParseGiveText(visible)), 7);
        var leak = App("var value=Hidden(n);return (int)Id(value);");
        Reject(() => new GivePackage([leak], modules: [hiddenPin]), "MS5106");
        var missing = hiddenPin.Link(SyntaxTree.ParseGiveText(leak));
        Check(missing.Diagnostics.Any(d => d.Code == "MS5106") && missing.InferredArguments.IsEmpty,
            "Private helper supplied evidence.");

        // The wrapper owns the inferred call. The consumer has its own nominal byte and sees no sealed source.
        var wrapper = new SourceText("namespace Wrapper;import Kit;" + Id +
            "public int Read(int n){return (int)Id(Make(n));}", "Wrapper.gv");
        var client = new SourceText("namespace App;import Wrapper;private record byte{int v;}" +
            "public int main(int n){return Read(n);}", caller.Path);
        var wire = GiveModule.CreateWithImports("Wrapper", [wrapper], [pin], new()).Write();
        var dependency = pin.Write();
        var modules = GiveModule.ReadMany([(wire, Hash(wire)), (dependency, Hash(dependency))], new());
        Check(modules.Single(m => m.Name == "Wrapper").UsesInferredCalls && !pin.UsesInferredCalls,
            "Lost wrapper inference marker.");
        var direct = new GivePackage([client, wrapper, kit], entries: ["App.main"]);
        Inspect(direct, wrapper, "byte");
        var reloaded = new GivePackage([client], modules: modules);
        Check(reloaded.InferredArgumentAt(wrapper.Path, At(wrapper)) == null &&
            reloaded.Model.Write().SequenceEqual(direct.Model.Write()), "Relocation changed the wrapper.");
        Retained(reloaded, 7);
        var binding = GiveModule.Link(SyntaxTree.ParseGiveText(client), modules);
        var relocated = new TextSpan(client.Text.Length + 1 + kit.Text.Length + 1 + At(wrapper).Start, 2);
        Check(binding.InferredArguments.GetValueOrDefault(relocated) == "byte", "Wrong relocated callee.");
        Scalar(binding, 7);
        Console.WriteLine($"Primitive inference passed {checks} checks.");
    }
}
