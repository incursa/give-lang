// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Monad.Compiler;

public static class GiveListRecoveryTests
{
    private const string Tail = "\nint Kept(int n){return n;}";

    public static void Test()
    {
        Trivia();
        DamagedLists();
        Edits();
        Pins();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static SyntaxTree Parse(string source)
    {
        var tree = SyntaxTree.ParseGiveText(new(source));
        Require(tree.ToFullString() == source, "Token tape changed");
        return tree;
    }

    private static void Trivia()
    {
        foreach (string gap in new[] { "\r", "\n", "\r\n", "/* 🌻\r\n */", "// ) ,\n" })
        {
            void Check(string expression, bool accepted)
            {
                var tree = Parse("int f(int x){return " + expression + ";}");
                Require(tree.Diagnostics.IsEmpty == accepted && tree.Root.UsesTrailingComma == accepted,
                    $"Unexpected list classification for {expression}");
            }
            Check($"F{gap}(x,)", false);
            Check($"F({gap}x,)", true);
            Check($"F(x{gap},)", true);
            Check($"F(x,{gap})", true);
            Check($"F(x,){gap}", false);
            Check($"F({gap}G(x,),)", false);
            Check($"F(G(x,{gap}),)", true);
            Check($"F(x,){gap}+G(x,)", false);
        }
    }

    private static void DamagedLists()
    {
        const string prefix = "int f(int x){return ";
        const string arrow = "F((int i, /* keep */\r\n=>G(i),\n)";
        string source = prefix + arrow + ";}" + Tail;
        var tree = Parse(source);
        var lambda = tree.Root.DescendantNodes().OfType<LambdaSyntax>().Single();
        Require(tree.Diagnostics is [{ Code: "MS2001" }] &&
            tree.MissingTokens is [{ Kind: TokenKind.CloseParen, Span.Length: 0 }] &&
            tree.MissingTokens[0].Span.Start == source.IndexOf(" /*", StringComparison.Ordinal) &&
            lambda.Parameters is [{ Text: "i" }] && lambda.Expression is InvocationSyntax { Name.Text: "G" } &&
            lambda.Arrow == new TextSpan(source.IndexOf("=>", StringComparison.Ordinal), 2) &&
            !tree.Root.UsesTrailingComma, "Lost callback or inserted a phantom parameter at the arrow");

        foreach (var (expression, code) in new[]
        {
            ("F(G(x,),\n)", "MS2005"),
            ("F((int i,,\n)=>i,\n)", "MS2005"),
            ("F((int i,\n)=>,\n)", "MS2004"),
            ("F((int i,\n)=>G(i,,\n),\n)", "MS2005")
        })
        {
            var broken = Parse(prefix + expression + ";}" + Tail);
            Require(broken.Diagnostics.Length == 1 && broken.Diagnostics[0].Code == code &&
                broken.Diagnostics[0].Span.Start <= prefix.Length + expression.LastIndexOf(',') &&
                broken.Root.Functions[^1].Name.Text == "Kept", $"Cascading or missing diagnostic in {expression}");
        }
    }

    // One token edit at a time. A missing receiver before newline trivia must
    // remain inside its field access or call even when followed by more commas.
    private static void Edits()
    {
        foreach (string seed in new[]
        {
            "int bad(int x){return F((int i,\n)=>G(i,\n),\n);}",
            "int bad(int x){var f=(int i,\n)=>G(i,\n); return f(x,\n);}",
            "int bad(int x){return F((int i,\r\n)=>i!=G(i,\n),\n);}"
        })
        {
            var original = Parse(seed + Tail);
            Require(original.Diagnostics.IsEmpty, seed);
            int start = seed.IndexOf("(int i", StringComparison.Ordinal);
            foreach (var token in original.Tokens.Where(t => t.Span.Start >= start && t.Span.Start < seed.Length))
            foreach (string edit in new[] { "", ",\n", "\n=>", "\n)", "/*c*/", "\n[", "\n.", "\n+" })
            {
                var tree = original.WithChanges([new(token.Span, edit)]);
                string expected = seed[..token.Span.Start] + edit + seed[token.Span.End..] + Tail;
                Require(tree.ToFullString() == expected && tree.Root.Functions[^1].Name.Text == "Kept" &&
                    tree.Root.Functions[^1].Span.Start == expected.Length - Tail.Length + 1 &&
                    tree.Diagnostics.All(d => d.Span.End <= expected.Length - Tail.Length), expected);
                foreach (var parent in tree.Root.DescendantNodes().Prepend(tree.Root))
                {
                    int end = parent.Span.Start;
                    foreach (var child in parent.ChildNodes())
                    {
                        Require(end <= child.Span.Start && child.Span.End <= parent.Span.End,
                            $"Misplaced {child.GetType().Name} within {parent.GetType().Name} in {expected}");
                        end = child.Span.End;
                    }
                }
            }
        }
    }

    private static string Pin(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Pins()
    {
        // Independent pins from the pre-S06 compiler (tree efd2d4c7).
        const string basis = "namespace Keys; public int Echo(int x /* comma,\r\n */){return x;}";
        const string derived = "namespace User; import Keys; public int Use(int x){return Echo(\r\nx /* , */);}";
        const string flat = "int Echo(int x /*,*/){return x;}";
        const string extended = "int Echo(int x){var n=x; n+=1; return n;}";
        const string keysPin = "ac9c4181bde7e13d412bf6ab63a71b6a3ba6b94b97a77b526497cbdef2b8d105";
        const string userPin = "f895f49cb6db7ce5c8c54b8ebfd8b4149580c0902e7379cc21ba68734c642969";
        static void Replay(byte[] bytes, string pin) =>
            Require(GiveModule.Read(bytes, pin).Write().SequenceEqual(bytes), "Replayed module changed");

        Replay(GiveModule.Create("Flat", Parse(flat)).Write(),
            "3195b1bec36d8e627644ef5d0d2b9a44389a19bb67ed7b7d43484318e418bab2");
        Replay(GiveModule.Create("Ext", Parse(extended)).Write(),
            "3a995f840df64406a9cd223ad96c8d58d1ee6c17d61037b790c35321f5438460");
        var keys = GiveModule.Create("Keys", [new SourceText(basis)]);
        byte[] old = keys.Write();
        Replay(old, keysPin);
        byte[] Consumer(string text) =>
            GiveModule.CreateWithImports("User", [new SourceText(text)], [keys], new()).Write();
        void Pair(byte[] bytes, string pin)
        {
            var replay = GiveModule.ReadMany([(bytes, pin), (old, keysPin)], new());
            Require(replay[0].Write().SequenceEqual(bytes) && replay[1].Write().SequenceEqual(old),
                "Changed dependent module or dependency");
        }
        Pair(Consumer(derived), userPin);

        byte[] modern = GiveModule.Create("Keys", [new SourceText(basis.Replace("*/)", "*/,)"))]).Write();
        byte[] dependent = Consumer(derived.Replace("*/)", "*/,)"));
        Replay(modern, Pin(modern));
        Pair(dependent, Pin(dependent));
        foreach (var (bytes, current, previous) in new[] { (modern, 23, 4), (dependent, 24, 22) })
        {
            string schema = $"give.module.v{current}";
            Require(JsonElement.Parse(bytes).GetProperty("schema").GetString() == schema, schema);
            byte[] relabeled = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(schema, $"give.module.v{previous}"));
            try
            {
                if (current == 23) Replay(relabeled, Pin(relabeled));
                else Pair(relabeled, Pin(relabeled));
            }
            catch (InvalidDataException error) when (error.Message.Contains("GV2123", StringComparison.Ordinal)) { continue; }
            throw new InvalidOperationException($"Accepted trailing comma as v{previous}");
        }
    }
}
