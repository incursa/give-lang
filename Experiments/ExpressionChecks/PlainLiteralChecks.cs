// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static class PlainLiteralChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Plain Give literal: " + message);
    }

    public static void Run()
    {
        const string prefix = "namespace Words;\r\npublic string main(){\rvar saved = ";
        const string valid = "\"💡\\uD83D\\uDCA1\\n\\\"\\\\";
        const string tail = ";var alias=saved;\nreturn alias;}";
        foreach (var (bad, rest) in new[] {
            ("\\q", "🌿"), ("\\💡", ""), ("\\u", ""), ("\\u12", ""), ("\\u00G", "0"),
            ("\\u0💡", ""), ("\\uD800", "🌿"), ("\\uDc00", "🌿"), ("\\udbff", "\\u0041"),
            ("\\uD800", "\\uD800\\uDC00"), ("\t", "💡")
        })
        {
            string token = valid + bad + rest + "\"";
            var file = new SourceText(prefix + token + tail, "Words.gv");
            var tree = SyntaxTree.ParseGiveText(file);
            var whole = new TextSpan(prefix.Length, token.Length);
            Check(tree.Diagnostics.IsEmpty && tree.ToFullString() == file.Text &&
                tree.Tokens.Single(t => t.Kind == TokenKind.QuotedText).Span == whole, "changed token");
            var issue = DataCompiler.BindGive(tree).Diagnostics.Single();
            var span = new TextSpan(prefix.Length + valid.Length, bad.Length);
            int column = "var saved = ".Length + valid.Length;
            Check(issue.Code == "GV2020" && issue.Span == span &&
                file.GetLinePosition(span.End) == (2, column + bad.Length) &&
                file.Format(issue).StartsWith($"Words.gv(3,{column + 1}): error GV2020:", StringComparison.Ordinal),
                $"wrong span for {bad}");
            foreach (var (mode, replay) in new[] { (GiveTextMode.LegacyExpansion, false), (GiveTextMode.Inline, true) })
                Check(DataCompiler.BindGive(tree, mode, replay).Diagnostics.Single() == issue with { Span = whole },
                    "changed historical diagnostic");
            var repaired = tree.WithChanges([new(span, "\\n")]);
            Check(DataCompiler.BindGive(repaired).Diagnostics.IsEmpty, "alias repair");
        }

        Dormant();
        Profiles();
        Console.WriteLine("PASS plain Give escape offsets, dormant package, alias repair, legacy diagnostics");
    }

    private static void Dormant()
    {
        const string before = "namespace Words;\ntext Unused(){return if(false){\"🧪";
        var dormant = new SourceText(before + "\\uDC00🌿\"}else{\"ok\"};}", "Z.gv");
        var entry = new SourceText("namespace Words; public int main(){return 1;}", "A.gv");
        try { _ = new GivePackage([entry, dormant]).Model; }
        catch (InvalidDataException ex) when (ex.InnerException is GiveSourceError error)
        {
            Check(error.File.Path == dormant.Path && error.Issue.Code == "GV2020" &&
                error.Issue.Span == new TextSpan(before.Length, 6), "relocated dormant error");
            return;
        }
        throw new Exception("Accepted malformed dormant literal");
    }

    private static void Profiles()
    {
        const string before = "text main(text s){var x=";
        var tree = SyntaxTree.ParseText(before + "\"💡\\q\";return x;}");
        var span = new TextSpan(before.Length, 6);
        Check(DataCompiler.Analyze(tree).Diagnostics.Any(d => d.Code == "MS5100" && d.Span == span) &&
            DataCompiler.AnalyzeLibrary(tree, ["main"]).Diagnostics.Any(d => d.Code == "MS5100" && d.Span == span),
            "changed data or library diagnostic");
        const string flow = "int main(){var x=";
        var app = SyntaxTree.ParseText(flow + "\"💡\\q\";return x;}");
        Check(Binder.Bind(app.Root).Diagnostics.Any(d =>
            d.Code == "MS3060" && d.Span == new TextSpan(flow.Length, 6)), "changed flow diagnostic");
        var broken = SyntaxTree.ParseGiveText(new(before + "\"💡\\\r\nreturn s;}"));
        Check(broken.Diagnostics.Any(d => d.Code == "MS1003" && d.Span == new TextSpan(before.Length, 1)) &&
            broken.Tokens.Single(t => t.Kind == TokenKind.Return).LeadingTrivia is [{ Text: "\r\n" }],
            "unfinished literal consumed the next line");
        var orphan = SyntaxTree.ParseGiveText(new(before + "\"\ud800\";return s;}"));
        Check(DataCompiler.BindGive(orphan).Diagnostics is [{ Code: "MS5114" } encoding] &&
            encoding.Span == new TextSpan(before.Length + 1, 1), "changed encoding diagnostic");
    }
}
