// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using static Monad.Compiler.GiveSyntax;
using static Monad.Compiler.TokenKind;

internal static partial class FrontendChecks
{
    private const string Demo = """
        namespace Demo;

        record Foo {
            int value;
            operation int Get() { return self.value + 1; }
        }

        private T Id<T>(T x) { return x; }

        public int main(int n) {
            return Id(Foo(n).Get());
        }
        """;

    private static readonly Record Foo = new("Foo", [new("int", "value")], [
        new("int", "Get", [], new Binary(new Field(new Name("self"), "value"), Plus, new GiveSyntax.Number(1)))]);
    private static readonly Function Identity = new("T", "Id", [new("T", "x")], new Name("x"), "T", Access.Private);
    private static readonly Call Instance = new("Foo", [new Name("n")]);
    private static readonly Call Getter = new("Get", [], Receiver: Instance);
    private static readonly Call Apply = new("Id", [Getter]);

    private static Function MainFunction(Expression expression) =>
        new("int", "main", [new("int", "n")], expression, Visibility: Access.Public);

    private static Record ChangeLiteral(Record record, int literal)
    {
        var member = record.Operations.Single();
        var body = (Binary)member.Result;
        return record with { Operations = [member with { Result = body with { Right = new GiveSyntax.Number(literal) } }] };
    }

    private static int checks;
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
    }

    private static SyntaxTree Read(string text, string path = "Demo.gv") =>
        SyntaxTree.ParseGiveText(new SourceText(text, path));

    private static byte[] Execute(GiveCompilation c, object expected, string entry = "Demo.main", int input = 7)
    {
        Check(c.Diagnostics.IsEmpty && c.Model != null, string.Join(" ", c.Diagnostics));
        var bytes = c.Model!.Write();
        var reopened = EntryPackage.Read(bytes);
        Check(bytes.SequenceEqual(reopened.Write()), "Reopening changed the model.");
        var runner = new EntryRunner(reopened.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        object first = runner.RunChecked([input]);
        object second = runner.Run([input]);
        Check(first.Equals(expected) && second.Equals(expected), $"{entry}({input}) expected {expected}, got {first} / {second}");
        return bytes;
    }

    private static SyntaxTree Printed(SyntaxTree created)
    {
        var actual = created.ToFullString();
        Check(created.IsConstructed && actual == created.SourceText.Text, "Generated text lost a token.");
        var parsed = Read(actual, created.SourceText.Path);
        Check(!parsed.IsConstructed && parsed.Diagnostics.IsEmpty, string.Join(" ", parsed.Diagnostics));
        Check(JsonSerializer.Serialize(created.Tokens) == JsonSerializer.Serialize(parsed.Tokens), "Generated tokens or trivia");
        Check(JsonSerializer.Serialize(created.Root) == JsonSerializer.Serialize(parsed.Root), $"Generated tree differs\n{actual}");
        Check(created.Namespace == parsed.Namespace && created.Imports.SequenceEqual(parsed.Imports), "Header");
        return parsed;
    }

    private static InvocationSyntax Use(SyntaxTree tree, string name) =>
        tree.Root.DescendantNodes().OfType<InvocationSyntax>().Single(c => c.Name.Text == name);

    private static void CheckDemo(GiveCompilation c, SyntaxTree tree, bool inferred)
    {
        var semantic = c.GetSemanticModel(tree);
        var outer = Use(tree, "Id");
        var inner = Use(tree, "Get");
        var id = semantic.GetCall(outer)!;
        var get = semantic.GetCall(inner)!;
        var record = tree.Root.Types.Single(r => r.Name.Text == "Foo");
        var method = record.Members.Single();
        Check(ReferenceEquals(semantic, c.GetSemanticModel(tree)) && ReferenceEquals(get, semantic.GetCall(inner)), "Cold query");
        Check(get.Binding is { Namespace: "Demo", DeclaringType: "Foo", Name: "Get", ReceiverType: "Foo",
                ResultType: "int", TypeArgument: null } && ReferenceEquals(get.Symbol?.Declaration, method) &&
              ReferenceEquals(get.Symbol, semantic.GetDeclaredSymbol(method)), "Wrong Get symbol");
        Check(id.Binding is { Namespace: "Demo", DeclaringType: null, Name: "Id", ResultType: "int",
            TypeArgument: "int", Arguments: [{ Type: "int", ParameterType: "int", IsReceiver: false }] } &&
            id.Binding.Inferred == inferred && ReferenceEquals(id.Symbol?.Declaration, tree.Root.Functions[0]), "Wrong Id symbol");
        var arg = id.Syntax.Arguments.Single();
        Check(arg.Span == inner.Span && tree.SourceText.Text.Substring(arg.Span.Start, arg.Span.Length) == "Foo(n).Get()",
            "Argument span");
        Check(ReferenceEquals(c.Package!.CallAt(tree.SourceText.Path, inner.Name.Span), get.Binding), "Detached answer");
        Check(c.Package.InferredArgumentAt(tree.SourceText.Path, outer.Name.Span) == (inferred ? "int" : null), "Editor evidence");
    }

    private static void Refuse(SyntaxTree tree, string code, string token, params SyntaxTree[] helpers)
    {
        var c = new GiveCompilation([tree, .. helpers]);
        var issue = c.Diagnostics.Single();
        var span = issue.Diagnostic.Span;
        Check(c.Model == null && c.Package == null && issue.Diagnostic.Code == code &&
            issue.Document == tree.SourceText && tree.SourceText.Text.Substring(span.Start, span.Length) == token,
            $"{tree.SourceText.Text}\n{issue}");
    }

    public static void Run()
    {
        var demo = new Document("Demo", [Foo, Identity, MainFunction(Apply)]);
        var first = demo.ToSyntaxTree("Demo.gv");
        var original = new GiveCompilation([first]);
        Check(ReferenceEquals(original.Package?.SourceTree("Demo.gv"), first), "Replaced the supplied document");
        var bytes = Execute(original, 8);
        CheckDemo(original, first, true);

        var edited = demo with { Declarations = demo.Declarations.SetItem(0, ChangeLiteral(Foo, 2)) };
        var second = edited.ToSyntaxTree("Demo.gv");
        var incremental = new GiveCompilation([second], previous: original);
        var changed = Execute(incremental, 9);
        Check(!changed.SequenceEqual(bytes), "Lost literal edit");
        CheckDemo(incremental, second, true);
        Check(incremental.GetSemanticModel(second).GetCall(Use(first, "Get")) == null, "Foreign occurrence");
        Check(Execute(original, 8).SequenceEqual(bytes), "Mutated earlier model");
        var printed = Printed(second);
        Check(Execute(new([printed]), 9).SequenceEqual(changed), "Changed print");

        foreach (var source in new[] { Printed(first), Read(Demo), Read(Demo.Replace("Id(Foo", "Id<int>(Foo")),
            (demo with { Declarations = [Foo, Identity, MainFunction(Apply with { TypeArgument = "int" })] }).ToSyntaxTree("Demo.gv") })
        {
            var control = new GiveCompilation([source]);
            Check(Execute(control, 8).SequenceEqual(bytes), "Text and tree disagree");
            CheckDemo(control, source, !source.SourceText.Text.Contains("Id<int>"));
        }
        var field = (demo with { Declarations = [Foo, Identity,
            MainFunction(new Call("Id", [new Field(Instance, "value")]))] }).ToSyntaxTree("Demo.gv");
        var fieldBytes = Execute(new([field]), 7);
        Check(Execute(new([Printed(field)]), 7).SequenceEqual(fieldBytes), "Field control");

        var bad = (demo with { Declarations = [Foo, Identity,
            MainFunction(new Call("Id", [Getter with { Function = "Missing" }]))] }).ToSyntaxTree("Demo.gv");
        Refuse(bad, "GV2011", "Missing");
        Refuse(Printed(bad), "GV2011", "Missing");
        var wrong = (demo with { Declarations = [Foo, Identity,
            MainFunction(new Call("Id", [new Name("false")], "int"))] }).ToSyntaxTree("Demo.gv");
        Refuse(wrong, "MS5108", "false");
        Refuse(Printed(wrong), "MS5108", "false");
        Groups();
        Imports();
        Console.WriteLine($"PASS {checks} Give frontend checks");
    }
}
