// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class HostStackChecks
{
    private sealed record Case(string Name, int Depth, string Kind);

    private static readonly Case[] Cases =
    [
        new("repair-58", 58, "repair"),
        new("locals-58", 58, "locals"),
        new("direct-57", 57, "direct"),
        new("direct-58", 58, "direct"),
        new("package-58", 58, "package"),
        new("wrong-type-16", 16, "wrong-type"),
        new("wrong-type-58", 58, "wrong-type"),
        new("direct-1024", 1024, "direct"),
        new("wrong-type-1024", 1024, "wrong-type"),
        new("member-96", 96, "member"),
        new("builtin-96", 96, "builtin"),
        new("predicate-96", 96, "predicate")
    ];

    // An exhausted process stack cannot be caught by the test driver. Each
    // case must finish in a fresh process with the launcher's ordinary stack.
    public static (int Verified, int Failing) Run()
    {
        int passed = 0, failed = 0;
        foreach (var test in Cases)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("No host."))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(HostStackChecks).Assembly.Location);
            start.ArgumentList.Add("--host-case");
            start.ArgumentList.Add(test.Name);
            using var child = Process.Start(start) ?? throw new InvalidOperationException("Child did not start.");
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            child.WaitForExit();
            string trace = output.GetAwaiter().GetResult();
            Console.Write(trace);
            Console.Error.Write(errors.GetAwaiter().GetResult());
            if (child.ExitCode == 0 && trace.TrimEnd().EndsWith($"PASS {test.Name}", StringComparison.Ordinal))
                passed++;
            else
            {
                Console.Error.WriteLine($"Failing host-stack/{test.Name} exit 0x{child.ExitCode:X8}");
                failed++;
            }
        }
        return (passed, failed);
    }

    public static int Child(string name)
    {
        var test = Cases.SingleOrDefault(c => c.Name == name);
        if (test == null) return 2;

        void Stage(string stage)
        {
            Console.WriteLine($"{name} {stage}");
            Console.Out.Flush();
        }

        var source = new StringBuilder("namespace Depth;");
        source.Append(test.Kind == "member"
            ? "private record Ticket{int value;operation int Pass(){return self.value;}}"
            : "private int Pass(int x){return x;}");
        source.Append("public int main(int n){");
        string leaf = test.Kind == "wrong-type" ? "false" : "n";
        if (test.Kind == "locals")
        {
            for (int i = 0; i < test.Depth; i++)
            {
                source.Append($"var p{i}=Pass({leaf});");
                leaf = $"p{i}";
            }
            source.Append("return ").Append(leaf);
        }
        else
        {
            var (prefix, suffix) = test.Kind switch
            {
                "member" => ("Ticket(", ").Pass()"),
                "builtin" => ("Pass(Narrow(Widen(", ")))"),
                "predicate" => ("Pass(if(", "==n){n}else{1/0})"),
                _ => ("Pass(", ")")
            };
            source.Append("return ");
            for (int i = 0; i < test.Depth; i++) source.Append(prefix);
            source.Append(leaf);
            for (int i = 0; i < test.Depth; i++) source.Append(suffix);
        }
        string text = source.Append(";}").ToString();
        var file = new SourceText(text, "Depth.gv");
        Stage("parse");
        var tree = SyntaxTree.ParseGiveText(file);
        CheckTree(tree, text, test.Depth);

        if (test.Kind == "repair")
        {
            Stage("repair");
            int at = text.LastIndexOf(')');
            string broken = text.Remove(at, 1);
            var original = SyntaxTree.ParseGiveText(new SourceText(broken, file.Path));
            if (original.Diagnostics is not [{ Code: "MS2001" } issue] || issue.Span.Start != at)
                throw new InvalidDataException($"Expected MS2001 at {at}, got {string.Join(", ", original.Diagnostics)}.");
            var fixedTree = original.WithChanges([new(new(at, 0), ")")]);
            CheckTree(fixedTree, text, test.Depth);
            if (original.ToFullString() != broken || original.Diagnostics is not [{ Code: "MS2001" }])
                throw new InvalidDataException("The edit changed the original tree.");
        }
        else
        {
            // The package-only path must stand on its own if binding fails.
            if (test.Kind != "package")
            {
                Stage("bind");
                var issues = DataCompiler.BindGive(tree).Diagnostics;
                if (test.Kind == "wrong-type")
                {
                    if (issues is not [{ Code: "MS5108" } issue] ||
                        issue.Span.Start != text.IndexOf("false", StringComparison.Ordinal) || issue.Span.Length != 5)
                        throw new InvalidDataException($"Expected MS5108 on false, got {string.Join(", ", issues)}.");
                }
                else if (!issues.IsEmpty) throw new InvalidDataException(string.Join(", ", issues));
            }
            if (test.Kind != "wrong-type")
            {
                Stage("package");
                var model = new GivePackage([file], entries: ["Depth.main"]).Model;
                Stage("reload");
                var bytes = model.Write();
                var reopened = EntryPackage.Read(bytes);
                if (!bytes.SequenceEqual(reopened.Write())) throw new InvalidDataException("Model changed after reload.");
                var runner = new EntryRunner(reopened.Link(["Depth.main"], [])["Depth.main"],
                    (_, _) => throw new InvalidOperationException("Unexpected host call."));
                Stage("execute");
                foreach (int n in new[] { int.MinValue, -17, 0, 23, int.MaxValue })
                    if (!Equals(runner.RunChecked([n]), n) || !Equals(runner.Run([n]), n))
                        throw new InvalidDataException($"The identity chain changed {n}.");
            }
        }
        Console.WriteLine($"PASS {name}");
        return 0;
    }

    private static void CheckTree(SyntaxTree tree, string text, int count)
    {
        if (!tree.Diagnostics.IsEmpty || tree.ToFullString() != text ||
            tree.Root.DescendantNodes().OfType<InvocationSyntax>().Count(c => c.Name.Text == "Pass") != count)
            throw new InvalidDataException($"Expected {count} calls and the original text, got {string.Join(", ", tree.Diagnostics)}.");
    }
}
