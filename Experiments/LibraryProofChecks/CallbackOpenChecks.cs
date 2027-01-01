// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

public static class CallbackOpenChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool condition, string reason)
        {
            if (!condition) throw new Exception(reason);
            checks++;
        }

        // No concrete calls. Every declaration must be checked with the
        // element type still abstract, including statically dormant branches.
        const string head = "namespace Open;\n";
        const string main = "\npublic int main(){return 7;}";
        void Probe(string declaration, string? expected = null)
        {
            var file = new SourceText(head + declaration + main, "Open.gv");
            var tree = SyntaxTree.ParseGiveText(file);
            Check(tree.Diagnostics.IsEmpty, $"Test syntax: {declaration}\n{string.Join("\n", tree.Diagnostics)}");
            var issues = DataCompiler.BindGive(tree).Diagnostics;
            Check(expected == null ? issues.IsEmpty : issues.Any(d => d.Code == expected),
                $"Standalone binding expected {expected ?? "success"}: {declaration}\n{string.Join("\n", issues)}");
            try
            {
                var model = new GivePackage([file]).Model;
                Check(expected == null && model.Exports is ["Open.main"], "Package binding: " + declaration);
            }
            catch (InvalidDataException ex) when (expected != null && ex.Message.Contains(expected, StringComparison.Ordinal))
            {
                checks++;
            }
        }

        const string scan = """
            private bool Inspect<Element>(Element[] source, bool(int) pass) {
                for (var index=0; index<Count(source); index++) {
                    if (!pass(index)) { return false; }
                }
                return true;
            }
            """;
        const string bounds = """
            private bool Within<U>(U[] data,int pos) {
                return pos >= 0 && pos < Count(data);
            }
            """;
        Probe(scan + bounds);
        Probe(scan.Replace("pass(index)", "pass((index))"));
        Probe("""
            private bool Accept<U>(bool(int) accept, U[] left, int n, U[] right, bool skip) {
                if (skip || n<0) { return true; }
                for (var i=0; i<Count(right); i++) {
                    if (i>=Count(left) || (i!=n && !accept(i))) { return false; }
                }
                return !skip && accept(n);
            }
            """);
        Probe("private bool Evaluate<Q>(Q[] xs, bool(int) f, int x){return f(x) || !f(0);}");
        Probe("private bool Choose<E>(E[] xs, bool(int) f){if(f(0)){return false;}else{return true;}}");
        Probe("private bool Empty<E>(E[] xs,bool(int) f){return true;}");

        foreach (string expression in new[]
        {
            "pass", "pass()", "pass(0,1)", "pass(source)", "pass(source[0])",
            "pass(true)", "pass(pass(0))", "pass(0u)", "pass(2147483648)",
            "Count(pass)", "pass(Count(false))", "source(0)", "pass.unknown", "NoSuch(0)",
            "0 && pass(0)", "!source", "true || pass(false)", "false && pass(source)",
            "if(false){pass(source)}else{true}", "source[0]==0", "pass(0)<1"
        }) Probe($"private bool Test<T>(T[] source,bool(int) pass){{return {expression};}}", "GV2082");

        foreach (string edit in new[]
        {
            scan.Replace("return true;", "return pass(index);"),
            scan.Replace("return true;", ""),
            scan.Replace("return true;", "if(pass(0)){return true;}"),
            scan.Replace("return false;", "return index;"),
            scan.Replace("return false;", "return false;return true;"),
            scan.Replace("!pass(index)", "index"),
            scan.Replace("!pass(index)", "pass(index) && pass(source)"),
            scan.Replace("Count(source)", "Count(index)"),
            scan.Replace("Count(source)", "Count(pass)"),
            scan.Replace("Count(source)", "pass(0)"),
            scan.Replace("index", "source"),
            scan.Replace("index", "pass"),
            "private int Count(int[] xs){return 0;}" + scan,
            scan.Replace("return true;", "var alias=pass;return alias(0);"),
            scan.Replace("return true;", "return Other<Element>(source,pass);") +
                "private bool Other<E>(E[] xs,bool(int) f){return f(0);}",
            scan.Replace("return true;", "return Within<Element>(source,0);") + bounds,
            bounds.Replace("pos >= 0", "data[0] >= 0"),
            bounds.Replace("Count(data)", "Count(pos)")
        }) Probe(edit, "GV2082");

        foreach (string declaration in new[]
        {
            "private bool Test<T>(T[] xs,bool(int) f,bool(int) g){return f(1);}",
            "private bool Test<T>(T x,bool(int) f){return true;}",
            "private int Test<T>(T[] xs,bool(int) f){return 1;}",
            "private bool Test<T>(T[] xs,T item,bool(int) f){return false;}",
            "private bool Test<T>(T[] xs,bool(int) f,int f){return true;}"
        }) Probe(declaration, "GV2085");
        // Declaration-site checking also runs on an imported, unused helper.
        // A true body is well typed even though that alone establishes no law.
        var consumer = new SourceText("namespace Client;import Scans;" + main, "Client.gv");
        var library = "namespace Scans;" + (scan + bounds).Replace("private bool", "public bool");
        GivePackage Import(string text) => new([consumer, new SourceText(text, "Scans.gv")]);
        var package = Import(library).Model;
        Check(package.Exports is ["Client.main"] && package.Definitions.Length == 1,
            "An unused callback introduced an executable definition.");
        try
        {
            _ = Import(library.Replace("pass(index)", "pass(source)")).Model;
            throw new Exception("An invalid callback was accepted from an unused import.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("GV2082", StringComparison.Ordinal) &&
            e.Message.Contains("Scans.gv", StringComparison.Ordinal))
        {
            checks++;
        }
        return checks;
    }
}
