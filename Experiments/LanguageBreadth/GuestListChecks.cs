// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class GuestListChecks
{
    private const string Example = "examples/learn/GuestList.gv";

    private static void Check(bool valid, string what)
    {
        if (!valid) throw new InvalidOperationException("Guest list: " + what);
    }

    private static SyntaxTree Parse(string source, string path) =>
        SyntaxTree.ParseGiveText(new SourceText(source, path));

    private static ScalarPlan Scalar(SyntaxTree syntax)
    {
        var analysis = DataCompiler.AnalyzeGive(syntax);
        if (analysis.Scalar == null) throw new Exception(string.Join(" ", analysis.Diagnostics));
        return ScalarPlan.Read(Encoding.UTF8.GetBytes(analysis.Scalar.Write()));
    }

    private static EntryRunner Runner(EntryPackage package, string entry)
    {
        var app = EntryPackage.Read(package.Write());
        var linked = app.Link([entry], [])[entry];
        Check(linked.Entry.Inputs is ["text"] && linked.Entry.Output == "text", "public text signature");
        return new EntryRunner(linked, (_, _) => throw new Exception("Unexpected authority"));
    }

    internal static void Test()
    {
        string source = File.ReadAllText(Example);
        var syntax = Parse(source, Example);
        Check(syntax.ToFullString() == source, "source fidelity");
        var scalar = Scalar(syntax);
        var one = new GivePackage([syntax.SourceText]);
        var single = Runner(one.Model, "Invitations.main");

        // Move the helper to a different file in the same namespace. Paths and
        // argument order can change. The program and visibility must stay put.
        int start = source.IndexOf("lines Clean(", StringComparison.Ordinal);
        Check(start > 0, "expected the Clean helper");
        string caller = source[..start];
        string body = source[start..];
        var left = new SourceText(caller, "Guests.gv");
        var right = new SourceText("namespace Invitations;\n" + body, "Helpers.gv");
        var two = new GivePackage([right, left]);
        Check(two.Model.Exports is ["Invitations.main"], "private helper escaped");
        Check(two.Model.Write().SequenceEqual(one.Model.Write()), "model changed after moving the helper");
        Check(two.VisibleFrom(left.Path).Any(s => s.Source == right &&
            s.Declaration is FunctionSyntax { Name.Text: "Clean" }), "same-namespace lookup");
        var split = Runner(two.Model, "Invitations.main");

        // Extract a public operation over the private helper. Keep the alias
        // boundary visible in source and compare both independent link paths.
        const string library = "namespace Contacts; public lines Prepare(lines xs){return Clean(xs);}";
        string client = caller.Replace("namespace Invitations;", "namespace Letters; import Contacts;")
            .Replace("Clean(", "Prepare(").Replace("string raw", "text raw");
        var api = new SourceText(library, "Public.gv");
        var helper = new SourceText("namespace Contacts;\n" + body, "Private.gv");
        var bytes = GiveModule.Create("Contacts", [api, helper]).Write();
        var moved = GiveModule.Create("Contacts", [new(helper.Text, "Other.gv"), new(api.Text, "Client.gv")]);
        Check(bytes.SequenceEqual(moved.Write()), "module changed after reorder and rename");
        var pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var module = GiveModule.Read(bytes, pin);
        var consumer = Parse(client, "Mail.gv");
        var linked = module.Link(consumer).Plan().Scalar ?? throw new Exception("Missing scalar client.");
        var package = new GivePackage([consumer.SourceText], modules: [module]);
        Check(!package.VisibleFrom("Mail.gv").Any(s =>
            s.Declaration is FunctionSyntax { Name.Text: "Clean" }), "import exposes private helper");
        var retained = Runner(package.Model, "Letters.main");

        using var fixtures = JsonDocument.Parse(File.ReadAllBytes(Example + ".tests.json"));
        int count = 0;
        foreach (var row in fixtures.RootElement.GetProperty("cases").EnumerateArray())
        {
            string input = row.GetProperty("input").GetString()!;
            string expected = row.GetProperty("value").GetString()!;
            count++;
            foreach (var plan in new[] { scalar, linked })
                Check(ScalarRunner.RunChecked(plan, input).Equals(expected) &&
                    ScalarRunner.Run(plan, input).Equals(expected), $"scalar case {count}");
            foreach (var runner in new[] { single, split, retained })
                Check(runner.RunChecked([input]).Equals(expected) &&
                    runner.Run([input]).Equals(expected), $"retained case {count}");
        }
        Check(count > 0, "no fixtures");

        var access = module.Link(Parse(client.Replace("Prepare(", "Clean("), "Mail.gv"));
        Check(!access.Diagnostics.IsEmpty, "consumer could call private Clean");
        var bad = Parse(source.Replace("Clean(SplitLines(raw))", "Clean(raw)"), Example);
        int raw = bad.SourceText.Text.IndexOf("Clean(raw)", StringComparison.Ordinal) + "Clean(".Length;
        Check(DataCompiler.BindGive(bad).Diagnostics.Any(d => d.Code == "MS5108" &&
            d.Span == new TextSpan(raw, 3)), "wrong argument diagnostic");
        const string inputWithBlank = "   \r\nAda";
        var reordered = Scalar(Parse(source.Replace("NonEmpty(TrimLines(names))", "TrimLines(NonEmpty(names))"), Example));
        Check(ScalarRunner.Run(scalar, inputWithBlank).Equals("Ada") &&
            ScalarRunner.RunChecked(reordered, inputWithBlank).Equals("\nAda"), "filtering before trim");
        Console.WriteLine($"PASS {count} guest lists through five checked/guided paths, scope, edit and rejection");
    }
}
