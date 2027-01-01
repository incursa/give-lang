// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class InferenceInfoChecks
{
    public static void Run()
    {
        const string local = "namespace App;private T Id<T>(T x){return x;}public int main(int n){" +
            "var a=Id(false);var b=Id(n);var c=Id<int>(7);if(a){return c;}else{return b;}}";
        const string owner = "namespace Depot;public record Result<T>{bool found;T value;}" +
            "public Result<T> Pair<T>(T x){return Result<T>(true,x);}" +
            "public T Read<T>(Result<T> r,T seed){return if(r.found){r.value}else{seed};}";
        const string buyer = "namespace Buyer;import Depot;private record Price{int cents;}" +
            "public int main(int n){var p=Pair(Price(n));var c=Read(p,p.value);return c.cents;}";
        int checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new Exception(name);
            checks++;
        }
        static TextSpan At(string source, string call) =>
            new(source.IndexOf(call, StringComparison.Ordinal), call.IndexOfAny(['(', '<']));
        var file = new SourceText(local, "App.gv");
        var syntax = SyntaxTree.ParseGiveText(file);
        var binding = DataCompiler.BindGive(syntax);
        Check(binding.Diagnostics.IsEmpty && binding.InferredArguments.Count == 2, "Expected two omitted arguments.");
        var app = new GivePackage([file]);
        foreach (var (call, type) in new[] { ("Id(false)", "bool"), ("Id(n)", "int"), ("Id<int>(7)", (string?)null) })
        {
            var span = At(local, call);
            Check(binding.InferredArguments.GetValueOrDefault(span) == type, "Standalone call span " + call);
            Check(app.InferredArgumentAt(file.Path, span) == type, "Retained call span " + call);
        }
        var bad = DataCompiler.BindGive(SyntaxTree.ParseGiveText(new SourceText(local.Replace("return b;", "return a;"), file.Path)));
        Check(!bad.Diagnostics.IsEmpty && bad.InferredArguments.IsEmpty, "Invalid binding published provisional arguments.");
        var library = new SourceText(owner, "Depot.gv");
        var module = GiveModule.Create("Depot", [library]);
        var main = new SourceText(buyer, "Z.gv");
        var before = new SourceText("namespace Buyer; // 🎫\r\nprivate int Extra(int n){return n;}", "A.gv");
        var direct = new GivePackage([main, before, library]);
        var sealedPackage = new GivePackage([before, main], modules: [module]);
        var changed = new SourceText(buyer.Replace("Price", "Money"), main.Path);
        var edited = new GivePackage([before, changed], sealedPackage, modules: [module]);
        foreach (var call in new[] { "Pair(Price", "Read(p" })
        {
            var span = At(buyer, call);
            Check(direct.InferredArgumentAt(main.Path, span) == "Price", "Original source " + call);
            Check(sealedPackage.InferredArgumentAt(main.Path, span) == "Price", "Pinned argument " + call);
            Check(edited.InferredArgumentAt(main.Path, span) == "Money", "Stale nominal argument " + call);
            Check(edited.InferredArgumentAt(before.Path, span) == null, "Span belongs to another file.");
            Check(edited.InferredArgumentAt(main.Path, new(span.Start, span.Length + 1)) == null, "Span includes the opening delimiter.");
        }
        Check(sealedPackage.SourceTree(main.Path)!.ToFullString() == buyer, "Binding changed the source.");
        Console.WriteLine($"PASS {checks} checked generic argument locations");
    }
}
