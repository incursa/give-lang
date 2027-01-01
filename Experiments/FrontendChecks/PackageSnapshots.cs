// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;

internal static partial class FrontendChecks
{
    private static GiveModule ReopenLibrary(string name, SourceText library)
    {
        var bytes = GiveModule.Create(name, [library]).Write();
        return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static SyntaxTree PackageTree(GivePackage package, SourceText file, string owner, params string[] imports)
    {
        var tree = package.SourceTree(file.Path) ?? throw new Exception($"Missing source tree for {file.Path}");
        Check(tree.Namespace == owner && tree.Imports.SequenceEqual(imports) &&
            tree.ImportsConsole == imports.Contains("Give.Console"),
            $"Wrong header for {file.Path}: namespace={tree.Namespace ?? "null"} imports=[{string.Join(',', tree.Imports)}]");
        Check(ReferenceEquals(tree, package.SourceTree(file.Path)) && ReferenceEquals(file, tree.SourceText) &&
            tree.Diagnostics.IsEmpty && tree.ToFullString() == file.Text, $"Snapshot changed for {file.Path}");
        return tree;
    }

    private static void PackageSnapshots()
    {
        var file = new SourceText("namespace Transit;import Kit;public int main(int n){return Next(n);}", "Demo.gv");
        var library = new SourceText("namespace Kit;public int Next(int n){return n+1;}", "Kit.gv");
        var parsed = SyntaxTree.ParseGiveText(file);
        var kit = SyntaxTree.ParseGiveText(library);
        const string entry = "Transit.main";
        var direct = new GiveCompilation([parsed, kit], entries: [entry]);
        var expected = Execute(direct, 8, entry);
        Check(ReferenceEquals(parsed, direct.Package!.SourceTree(file.Path)), "Lost a supplied tree");
        var source = new GivePackage([file, library], entries: [entry]);
        var pin = ReopenLibrary("Kit", library);
        var pinned = new GivePackage([file], modules: [pin], entries: [entry]);
        SameSyntax(PackageTree(source, library, "Kit"), kit);
        Check(pinned.SourceTree(library.Path) == null && source.SourceTree("demo.gv") == null,
            "An unavailable source became editable");

        foreach (var package in new[] { source, pinned })
        {
            var tree = PackageTree(package, file, "Transit", "Kit");
            SameSyntax(tree, parsed);
            Inspect.Verify(tree);
            var call = Use(tree, "Next");
            Check(package.CallAt(file.Path, call.Name.Span) is { Namespace: "Kit", Name: "Next" },
                "The source call lost its package binding");
            Check(package.Model.Write().SequenceEqual(expected), "A package view changed the executable model");
            Check(DataCompiler.BindGive(tree).Diagnostics is [{ Code: "GV4012" }],
                "An editor snapshot carried its package into standalone binding");
            var detached = new GiveCompilation([tree], modules: [pin], entries: [entry]);
            Check(detached.Diagnostics is [{ Diagnostic.Code: "GV4001" }] &&
                !detached.GetSemanticModel(tree).HasBinding && detached.Model == null,
                "A package-specific root was accepted as an independent parse");

            // Editing starts a fresh standalone snapshot. It must bind against
            // the new dependency set and leave the package's old view intact.
            int start = file.Text.IndexOf("Kit", StringComparison.Ordinal);
            var changed = tree.WithChanges([new(new(start, 3), "Other")]);
            SameSyntax(changed, Read(file.Text.Replace("Kit", "Other"), file.Path));
            var stale = new GiveCompilation([changed], modules: [pin], entries: [entry]);
            Check(!stale.Diagnostics.IsEmpty && stale.Package == null && !stale.GetSemanticModel(changed).HasBinding,
                "An unavailable import used the previous package");
            var other = Read("namespace Other; public int Next(int n){return n+2;}", "Other.gv");
            var rebound = new GiveCompilation([changed, other], entries: [entry]);
            Execute(rebound, 9, entry);
            Check(rebound.GetSemanticModel(changed).GetCall(Use(changed, "Next"))?.Binding.Namespace == "Other" &&
                rebound.GetSemanticModel(changed).GetCall(call) == null, "Binding crossed snapshots");
            var broken = tree.WithChanges([new(new(start, 3), "Kit.")]);
            Check(!broken.Diagnostics.IsEmpty && broken.Namespace == null && broken.Imports.IsEmpty &&
                !broken.ImportsConsole && new GiveCompilation([broken]).Model == null,
                "A damaged import inherited the package header");
            SameSyntax(broken, Read(file.Text.Replace("Kit", "Kit."), file.Path));
            Check(ReferenceEquals(tree, PackageTree(package, file, "Transit", "Kit")) &&
                package.Model.Write().SequenceEqual(expected), "A later edit changed its source package");
        }

        var duplicate = new SourceText(library.Text, file.Path);
        var ambiguous = new GivePackage([file, duplicate], entries: [entry]);
        Check(ambiguous.SourceTree(file.Path) == null && ambiguous.SourceTree("missing.gv") == null,
            "Guessed a header for an ambiguous or missing path");

        HeaderFailures(source, file, library);
        PhysicalHeaders();
        ConsoleHeaders();
        TheoremHeaders();
    }

    private static void HeaderFailures(GivePackage previous, SourceText file, SourceText library)
    {
        const string valid = "namespace Transit;import Kit;";
        var original = PackageTree(previous, file, "Transit", "Kit");
        foreach (var (replacement, code, complete) in new[]
        {
            ("namespace Transit;import Transit;", "GV4001", false),
            ("namespace Transit;import Kit;import Kit;", "GV4001", false),
            ("namespace Transit;import Kit;import Give.Console.;", "GV4001", false),
            ("namespace Transit;import Ki?t;", "MS1001", false),
            (valid + "/* unfinished", "MS1002", true),
            (valid + "/*\U0001d11e*/?", "MS1001", true)
        })
        {
            var edited = original.WithChanges([new(new(0, valid.Length), replacement)]);
            SameSyntax(edited, Read(file.Text.Replace(valid, replacement), file.Path));
            Check(edited.Diagnostics is [var d] && d.Code == code && !edited.ImportsConsole &&
                (complete ? edited.Namespace == "Transit" && edited.Imports is ["Kit"]
                          : edited.Namespace == null && edited.Imports.IsEmpty),
                $"Wrong header or diagnostic for {replacement}");
            foreach (var prior in new GivePackage?[] { null, previous })
            {
                try
                {
                    _ = new GivePackage([edited.SourceText, library], previous: prior, entries: ["Transit.main"]);
                    throw new Exception($"Published a damaged package for {replacement}");
                }
                catch (InvalidDataException error) when (error.InnerException is GiveSourceError issue)
                {
                    Check(ReferenceEquals(issue.File, edited.SourceText) && issue.Issue == edited.Diagnostics.Single(),
                        $"Package diagnostic or UTF-16 span changed for {replacement}");
                }
            }
        }
        Check(ReferenceEquals(original, PackageTree(previous, file, "Transit", "Kit")),
            "A failed package replaced the previous source view");
    }

    private static void PhysicalHeaders()
    {
        // A combined namespace binds with a sorted union of imports. Each
        // document must expose its own order, comments and original coordinates.
        const string imports = "import Zebra /* name */ . Tools;\r\nimport Alpha.Tools;";
        var caller = new SourceText("// import Decoy;\r\nnamespace Transit.Line;\n" + imports +
            "\rpublic int main(int n) { return Relay(Scale(Offset(n))); }\n// \U0001D11E", "Line.gv");
        var peer = new SourceText("namespace Transit.Line; private int Relay(int n){return n;}", "Relay.gv");
        var alpha = new SourceText("namespace Alpha.Tools;public int Offset(int n){return n+1;}", "Alpha.gv");
        var zebra = new SourceText("namespace Zebra.Tools;public int Scale(int n){return n*2;}", "Zebra.gv");
        const string entry = "Transit.Line.main";
        var before = new GivePackage([peer, zebra, caller, alpha], entries: [entry]);
        var original = PackageTree(before, caller, "Transit.Line", "Zebra.Tools", "Alpha.Tools");
        SameSyntax(original, SyntaxTree.ParseGiveText(caller));
        SameSyntax(PackageTree(before, peer, "Transit.Line"), SyntaxTree.ParseGiveText(peer));
        Inspect.Verify(original);

        var reversed = new SourceText(caller.Text.Replace(imports, "import Alpha.Tools;\nimport Zebra.Tools;"), caller.Path);
        var warm = new GivePackage([alpha, reversed, peer, zebra], previous: before, entries: [entry]);
        var cold = new GivePackage([reversed, peer, alpha, zebra], entries: [entry]);
        var edited = PackageTree(warm, reversed, "Transit.Line", "Alpha.Tools", "Zebra.Tools");
        SameSyntax(edited, PackageTree(cold, reversed, "Transit.Line", "Alpha.Tools", "Zebra.Tools"));
        Check(warm.Model.Write().SequenceEqual(cold.Model.Write()) &&
            original.Imports is ["Zebra.Tools", "Alpha.Tools"] && original.ToFullString() == caller.Text,
            "A reordered import list leaked across snapshots");
        foreach (var (package, tree) in new[] { (before, original), (warm, edited) })
        {
            var call = Use(tree, "Scale");
            Check(package.CallAt(caller.Path, call.Name.Span)?.Namespace == "Zebra.Tools" &&
                tree.SourceText.Text.Substring(call.Name.Span.Start, call.Name.Span.Length) == "Scale",
                "Wrong per-file location after a header edit");
        }

        var helper = new SourceText("namespace Kit; private T Id<T>(T x){return x;}", "Id.gv");
        var user = new SourceText("namespace Kit; public int Evaluate(int n){return Id<int>(n);}", "Evaluate.gv");
        var client = new SourceText("namespace Transit;import Kit;public int main(int n){return Evaluate(n);}", "Client.gv");
        var contextual = new GivePackage([client, helper, user]);
        var observed = PackageTree(contextual, user, "Kit");
        Check(!SyntaxTree.ParseGiveText(user).Diagnostics.IsEmpty && Use(observed, "Id").TypeArgument?.Text == "int",
            "Reparsing the body discarded a peer's generic header");
        Check(ReferenceEquals(observed, contextual.SourceTree(user.Path)) && !observed.IsConstructed,
            "The context-aware root was replaced");
        Reject<InvalidDataException>(() => new GivePackage([client, user], previous: contextual),
            "The removed peer still supplied a generic declaration");
    }

    private static void ConsoleHeaders()
    {
        var lib = new SourceText("namespace Kit;public int Next(int n){return n+1;}", "Kit.gv");
        var pin = ReopenLibrary("Kit", lib);
        foreach (bool first in new[] { true, false })
        {
            string[] names = first ? ["Give.Console", "Kit"] : ["Kit", "Give.Console"];
            var caller = new SourceText("namespace Screen;\n" + string.Concat(names.Select(n => $"import {n};\r\n")) +
                "public int main(int n){Console.WriteLine(FormatInt(Next(n)));return 0;}", "Screen.gv");
            var direct = GivePackage.BindConsole(caller, [lib]);
            var pinned = GivePackage.BindConsole(caller, modules: [pin]);
            var tree = PackageTree(direct, caller, "Screen", names);
            SameSyntax(tree, PackageTree(pinned, caller, "Screen", names));
            SameSyntax(tree, SyntaxTree.ParseGiveText(caller));
            Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()) &&
                DataCompiler.BindGive(tree).Diagnostics is [{ Code: "GV4012" }],
                "The Console view carried an imported binding into a standalone query");
            var archived = new GiveProject("give", tree).ForBundleReplay("give.bundle.v26").Tree;
            Check(archived.Namespace == "Screen" && archived.Imports.SequenceEqual(names) &&
                archived.ImportsConsole && archived.ToFullString() == caller.Text, "Replay dropped the source header");

            const string line = "import Give.Console;\r\n";
            var without = tree.WithChanges([new(new(caller.Text.IndexOf(line, StringComparison.Ordinal), line.Length), "")]);
            Check(!without.ImportsConsole && without.Imports is ["Kit"] && tree.ImportsConsole,
                "Removing the Console import retained a stale flag");
            Reject<InvalidDataException>(() => GivePackage.BindConsole(without.SourceText, [lib]),
                "A removed Console import still enabled Console binding");
        }
    }

    private static void TheoremHeaders()
    {
        var library = new SourceText("namespace Facts; public theorem Same(int n) proves n+0 == n { by AddZero(n); }", "Facts.gv");
        var caller = new SourceText("namespace Rules; import Facts; public theorem Local(int n) proves n+0 == n { by AddZero(n); }", "Rules.gv");
        var facts = new GiveTheorems([caller, library]);
        var proof = facts.SourceTree(caller.Path) ?? throw new Exception("Missing theorem source");
        Check(proof.Namespace == "Rules" && proof.Imports is ["Facts"] && !proof.ImportsConsole &&
            proof.Root.Theorems is [{ Name.Text: "Local" }] && proof.ToFullString() == caller.Text,
            "Theorem navigation lost its physical header");
        Check(facts.SourceTree(library.Path) is { Namespace: "Facts", Imports: [] } &&
            facts.SourceTree("missing.gv") == null, "Theorem header leaked across documents");
        Reject<InvalidDataException>(() => new GiveTheorems([caller]), "An import bound without its theorem library");
    }
}
