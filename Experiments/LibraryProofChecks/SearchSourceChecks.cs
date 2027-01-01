// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation.Proofs;

public static class SearchSourceChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool valid, string context)
        {
            if (!valid) throw new Exception(context);
            checks++;
        }
        string fixture = Path.Combine(AppContext.BaseDirectory, "predicates");
        string FileSource(string name) => File.ReadAllText(Path.Combine(fixture, name + ".gv"));
        string predicates = FileSource("Predicates");
        string imported = FileSource("ImportedOrdinals");
        GiveTheorems Build(params (string Path, string Body)[] files) => new(
            [.. files.Select(f => new SourceText(f.Body, f.Path + ".gv"))]);
        GiveTheorems Good(params (string Path, string Body)[] files)
        {
            var result = Build(files);
            ProofChecker.Check(result.Model);
            checks++;
            return result;
        }
        void Reject(string code, params (string Path, string Body)[] files)
        {
            try { Build(files); }
            catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
            { checks++; return; }
            throw new Exception("Expected " + code + " for " + string.Join(",", files.Select(f => f.Path)));
        }
        string Hash(ProofModel model) => Convert.ToHexStringLower(SHA256.HashData(model.Write()));
        var colocated = Good(("Colocated", FileSource("Colocated")));
        Check(Hash(colocated.Model) == "89020f0eef0b4ee3fb3116c4bb09b2421b74630fb606cd8cd61d35d9bae4b65c",
            "Colocated neutral proof bytes changed.");
        var separate = Good(("Predicates", predicates), ("Imported", imported));
        Check(separate.Model.Theorems is [{ Steps: [{ Kind: "Instantiate" }] }],
            "Imported predicate did not infer one checked substitution.");
        var rates = Good(("Predicates", predicates), ("Rates", FileSource("RateLaws")));
        Check(Hash(rates.Model) == "f6a4effdab9682937b02bda17bc866182cfa7a750c6b7d5eadf8dad6d912cc80",
            "Progression neutral proof bytes changed.");

        // The implementation is recognized by its checked body, not by the
        // ordinary generic helper's source name or its parameter spelling.
        var renamedLibrary = predicates.Replace("ForAll", "Every", StringComparison.Ordinal)
            .Replace("InBounds", "Inside", StringComparison.Ordinal);
        var renamedClient = imported.Replace("ForAll", "Every", StringComparison.Ordinal)
            .Replace("InBounds", "Inside", StringComparison.Ordinal);
        var renamed = Good(("Predicates", renamedLibrary), ("Imported", renamedClient));
        Check(renamed.Model.Write().AsSpan().SequenceEqual(separate.Model.Write()),
            "Renaming ordinary predicate helpers changed the neutral theorem.");
        var alpha = imported.Replace("(int j) => c[j] == j", "(int row) => c[row] == row", StringComparison.Ordinal);
        Check(alpha != imported && Good(("Predicates", predicates), ("Imported", alpha)).Model.Theorems[0]
            .Steps[0].Kind == "Instantiate", "A fresh row binder should infer the same law.");
        const string all = "    requires ForAll<int>(c, (int j) => c[j] == j);\n";
        const string bound = "    requires InBounds<int>(c, i);\n";
        var reorderedSource = imported.Replace(all + bound, bound + all, StringComparison.Ordinal);
        var reordered = Good(("Predicates", predicates), ("Imported", reorderedSource));
        Check(reorderedSource != imported && reordered.Model.Theorems[0].Steps[0]
            .References.SequenceEqual([1, 0]), "Reordered hypotheses need reordered proof citations.");

        Reject("GV2113", ("Predicates", predicates), ("Imported", imported.Replace("ForAll<int>", "Missing<int>", StringComparison.Ordinal)));
        Reject("GV2082", ("Predicates", predicates.Replace("predicate(j)", "predicate(true)", StringComparison.Ordinal)),
            ("Imported", imported));
        // An integer expression is a legal callback argument. The shifted
        // index still cannot prove a predicate over the original positions.
        string shifted = predicates.Replace("predicate(j)", "predicate(j+1)", StringComparison.Ordinal);
        _ = GiveModule.Create("Give.Predicates", [new SourceText(shifted, "Predicates.gv")]);
        Reject("GV2115", ("Predicates", shifted), ("Imported", imported));
        var localShadow = imported.Replace("public theorem", "private bool ForAll<T>(T[] values, bool(int) predicate) { return true; }\npublic theorem", StringComparison.Ordinal);
        Reject("GV2115", ("Predicates", predicates), ("Imported", localShadow));
        Reject("GV2115", ("Predicates", predicates),
            ("Imported", imported.Replace("ForAll<int>(c", "ForAll<bool>(c", StringComparison.Ordinal)));
        var wrong = imported.Replace("c[j] == j", "c[j] == j + 1", StringComparison.Ordinal);
        Reject("GV2115", ("Predicates", predicates), ("Imported", wrong));

        const string privateLemma = """
            namespace Give.Hidden;
            import Give.Predicates;
            private theorem TotalBound(int[] c, int x) proves InBounds<int>(c, x+0) == InBounds<int>(c, x) {
                by AddZero(x);
                by Congruence(InBounds<int>(c, x+0), InBounds<int>(c, x), 0);
            }
            """;
        const string client = """
            namespace Give.ZClient;
            import Give.Predicates;
            import Give.Hidden;
            public theorem Reuse(int[] data, int y) proves InBounds<int>(data, y+0) == InBounds<int>(data, y) {
                rewrite forward;
            }
            """;
        Reject("GV2115", ("Predicates", predicates), ("Hidden", privateLemma), ("Client", client));
        var publicLemma = privateLemma.Replace("private theorem", "public theorem", StringComparison.Ordinal);
        var visible = Good(("Predicates", predicates), ("Hidden", publicLemma), ("Client", client));
        Check(visible.Model.Theorems.Any(t => t.Name == "Give.ZClient.Reuse" && t.Steps is [{ Kind: "Use" }]),
            "A visible imported lemma should infer Use.");
        var earlierNamespace = client.Replace("Give.ZClient", "Give.Client", StringComparison.Ordinal);
        var early = Good(("Client", earlierNamespace), ("Hidden", publicLemma), ("Predicates", predicates));
        Check(early.Model.Theorems.Any(t => t.Name == "Give.Client.Reuse" && t.Steps is [{ Kind: "Use" }]),
            "Import order must not depend on namespace lexical order.");

        string parameters = string.Join(", ", Enumerable.Range(0, 8).Select(i => "int v" + i));
        string wide = $"namespace A; public theorem Wide({parameters}) proves v0+0==v0 {{ by AddZero(v0); }}";
        string unknown = $"namespace Z; import A; public theorem Unknown({parameters}) proves v0+1==v0 {{ rewrite forward; }}";
        Reject("exceeded 512", ("Wide", wide), ("Unknown", unknown));
        return checks;
    }
}
