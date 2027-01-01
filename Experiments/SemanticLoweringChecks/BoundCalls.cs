// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;
using static Monad.Compiler.GiveSyntax;

internal static partial class Program
{
    private const string Cell = "record.Cell.count.int.code.int@unit.Supply";
    private const string Tray = "record.Tray.left.(Cell.count.int.code.int).label.int.right.(Cell.count.int.code.int)@unit.Supply";

    // Pick returns a record, with a second, differently typed Pick in scope.
    // The consumer's generic call and projection both depend on that selection.
    private static void BoundCalls()
    {
        var n = new Name("n");
        var selected = new Call("Pick", [], Receiver: new Group(new Call("Make", [n])));
        var relay = new Call("Relay", [new Group(selected)]);
        var identity = new Function("T", "Relay", [new("T", "x")], new Name("x"), "T", Access.Private);
        var other = new Record("Ticket", [new("int", "code")], [
            new("int", "Pick", [], new Field(new Name("self"), "code"))]);

        SyntaxTree Client(Call call) => new Document("Receiver", [
            other, identity, new Function("int", "main", [new("int", "n")],
                new Field(new Group(call), "count"), Visibility: Access.Public)
        ], ["Supply"]).ToSyntaxTree("app/Use.gv");

        SyntaxTree Supply(int delta) => new Document("Supply", [
            new Record("Tray", [new("Cell", "left"), new("int", "label"), new("Cell", "right")],
                [new("Cell", "Pick", [], new Field(new Name("self"), "right"))], Access.Public),
            new Record("Cell", [new("int", "count"), new("int", "code")], Visibility: Access.Public),
            new Function("Tray", "Make", [new("int", "n")], new Call("Tray", [
                new Call("Cell", [new Number(90), new Number(91)]), new Number(42),
                new Call("Cell", [new Binary(n, TokenKind.Plus, new Number(delta)), new Number(99)])
            ]), Visibility: Access.Public)
        ]).ToSyntaxTree("lib/Make.gv");

        var app = Client(relay);
        var library = Supply(1);
        var original = new GiveCompilation([app, library]);
        var model = CheckCalls(original, app, true);
        Check(ReferenceEquals(original.Package!.SourceTree(app.SourceText.Path), app), "Replaced the constructed tree");
        var parsed = Parse(app.ToFullString(), app.SourceText.Path);
        var source = new GiveCompilation([Parse(library.ToFullString(), library.SourceText.Path), parsed]);
        var printed = CheckCalls(source, parsed, true);
        var explicitApp = Client(relay with { TypeArgument = "Cell" });
        var explicitModel = CheckCalls(new([explicitApp, library]), explicitApp, false);
        Check(model.Write().SequenceEqual(printed.Write()) && model.Write().SequenceEqual(explicitModel.Write()),
            "Direct, printed and explicit calls produced different models");
        Expect(Reopen(model, ModelProfile.OwnedEntries), "Receiver.main", (7, 8), (-3, -2), (int.MaxValue, ScalarFailure.Overflow));

        var changed = Supply(2);
        var edited = new GiveCompilation([changed, app], previous: original);
        var revised = CheckCalls(edited, app, true);
        Check(revised.Write().SequenceEqual(RequireModel(new([app, changed])).Write()), "Stale dependency");
        Expect(Reopen(revised, ModelProfile.OwnedEntries), "Receiver.main", (7, 9));
        Expect(RequireModel(original), "Receiver.main", (7, 8));

        var wrong = Client(relay with { TypeArgument = "Ticket" });
        Refuse(new([wrong, library], previous: original), "MS3058");
        var removed = new GiveCompilation([app, Parse(library.ToFullString().Replace("Pick(", "Choose("),
            library.SourceText.Path)], previous: original);
        Check(removed.Model == null && !removed.Diagnostics.IsEmpty, "Used a stale receiver declaration");
    }

    private static void Refuse(GiveCompilation compilation, string code)
    {
        Check(compilation.Model == null && compilation.Diagnostics.Any(d => d.Diagnostic.Code == code),
            $"Expected {code}, got {string.Join("\n", compilation.Diagnostics)}");
    }

    private static void OrdinaryCalls()
    {
        // Internal operation names are legal names for ordinary declarations.
        // The call target distinguishes them even for a record-valued result.
        foreach (string name in new[] { "Field", "Record", "Copy", "Select", "BlockState", "ResultPayload", "CaptureRecord" })
        {
            var tree = Parse($$"""
                namespace Local;
                record Pair { int left; int right; }
                private Pair {{name}}(int n) { return Pair(20/n, n+1); }
                public int main(int n) { return {{name}}(n).right; }
                """);
            var binding = DataCompiler.BindGive(tree);
            var analysis = binding.Plan();
            var scalar = analysis.Scalar ?? throw new Exception(string.Join("\n", analysis.Diagnostics));
            Expect(name, (n, prepared) => prepared ? ScalarRunner.Run(scalar, n) : ScalarRunner.RunChecked(scalar, n),
                (0, 1), (7, 8));
            var model = RequireModel(new([tree]));
            var main = model.Definitions.Single(d => d.Name == "Local.main").Plan;
            Check(main.Steps.Any(s => s.Activity.Name == "call.Local." + name &&
                s.Activity.Type == "record.Pair.left.int.right.int@unit.Local"), "Lost call to " + name);
            Expect(Reopen(model, ModelProfile.OwnedEntries), "Local.main", (0, 1), (7, 8));
        }
    }

    private static EntryPackage CheckCalls(GiveCompilation compilation, SyntaxTree tree, bool inferred)
    {
        var model = RequireModel(compilation);
        var semantic = compilation.GetSemanticModel(tree);
        GiveCallSite Site(string name) => semantic.GetCall(tree.Root.DescendantNodes()
            .OfType<InvocationSyntax>().Single(c => c.Name.Text == name)) ?? throw new Exception("No binding for " + name);
        Check(Site("Pick") is { Binding: { Namespace: "Supply", DeclaringType: "Tray", ResultType: "Cell",
            ReceiverType: "Tray" }, Symbol.DeclaringType: "Tray" }, "Wrong receiver binding");
        var relay = Site("Relay").Binding;
        Check(relay is { ResultType: "Cell", TypeArgument: "Cell", Arguments: [{ Type: "Cell", ParameterType: "Cell" }] } &&
            relay.Inferred == inferred, "Wrong closed helper");
        var body = model.Definitions.Single(d => d.Name == "Receiver.main").Plan;
        var calls = body.Steps.Select(s => s.Activity).Where(a => a.Name.StartsWith("call.", StringComparison.Ordinal)).ToArray();
        Check(calls is [{ Name: "call.Supply.Make", Type: Tray }, { Name: "call.Supply.Tray.Pick", Type: Cell }, { Type: Cell }],
            "Call result disagrees with the selected declaration");
        var target = model.Definitions.Single(d => d.Name == calls[2].Name[5..]).Plan;
        Check(target.Steps[0].Activity is { Form: Form.Argument, Type: Cell } &&
            target.Steps[target.Result - 1].Activity.Type == Cell, "Wrong helper signature");
        var pick = model.Definitions.Single(d => d.Name == "Supply.Tray.Pick").Plan;
        Check(pick.Steps.Any(s => s.Activity is { Name: "Field.3", Type: Cell }), "Projected by ordinal instead of leaf offset");
        return model;
    }
}
