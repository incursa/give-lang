// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;
using static Monad.Compiler.GiveSyntax;

internal static partial class FrontendChecks
{
    private const ModelProfile Owned = ModelProfile.OwnedEntries;
    private const string Entry = "Demo.main";

    // Independent of syntax, binding and serialization. The receiver copy is a
    // prerequisite of the member body. A field projection has no such edge.
    private static EntryPackage DirectModel(int increment, bool extra, bool project)
    {
        string port = extra ? "record.Foo.value.int.extra.int@unit.Demo" : "record.Foo.value.int@unit.Demo";
        static Activity ParameterOf(string type) => new(1, Form.Argument, "Parameter", type, [], [], [], Literal: 0);
        var identity = new NamedPlan("Demo.Id_of_int", Plan.Create([ParameterOf("int")], 1));
        string operation = project ? "Field.0" : "call.Demo.Foo.Get";
        var main = new NamedPlan(Entry, extra ? Plan.Create([
            ParameterOf("int"),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 10),
            new(3, Form.Apply, "Div", "int", [2, 1], [], []),
            new(4, Form.Apply, "Record", port, [1, 3], [], []),
            new(5, Form.Apply, operation, "int", [4], [], []),
            new(6, Form.Apply, "call.Demo.Id_of_int", "int", [5], [], [])
        ], 6) : Plan.Create([
            ParameterOf("int"),
            new(2, Form.Apply, "Record", port, [1], [], []),
            new(3, Form.Apply, operation, "int", [2], [], []),
            new(4, Form.Apply, "call.Demo.Id_of_int", "int", [3], [], [])
        ], 4));
        if (project) return new([identity, main], [Entry]);

        var get = new NamedPlan("Demo.Foo.Get", Plan.Create([
            ParameterOf(port),
            new(2, Form.Apply, "Copy", port, [1], [], []),
            new(3, Form.Apply, "Field.0", "int", [1], [], [2]),
            new(4, Form.Constant, "Const", "int", [], [], [2], Literal: increment),
            new(5, Form.Apply, "Add", "int", [3, 4], [], [2]),
            new(6, Form.Apply, "Copy", "int", [5], [], [2])
        ], 6));
        return new([get, identity, main], [Entry]);
    }

    private static EntryPackage Lower(SyntaxTree tree, bool constructed, string argument, bool project)
    {
        var compilation = new GiveCompilation([tree]);
        Check(compilation.Diagnostics.IsEmpty && compilation.Model != null, string.Join(" ", compilation.Diagnostics));
        Check(tree.IsConstructed == constructed && ReferenceEquals(compilation.Package!.SourceTree(tree.SourceText.Path), tree),
            "Wrong lowering input");
        var semantic = compilation.GetSemanticModel(tree);
        var id = Use(tree, "Id");
        var span = id.Arguments.Single().Span;
        Check(tree.SourceText.Text.Substring(span.Start, span.Length) == argument, "Wrong Id argument occurrence");
        var main = compilation.Model!.Definitions.Single(d => d.Name == Entry).Plan;
        void CallSite(InvocationSyntax call, int slot, string target)
        {
            var site = semantic.GetCall(call)!;
            Check(ReferenceEquals(site.Syntax, call) && ReferenceEquals(site.Binding,
                compilation.Package!.CallAt(tree.SourceText.Path, call.Name.Span)), "Detached call fact");
            Check(site.Binding is { Namespace: "Demo", ResultType: "int" } &&
                main.Steps[slot - 1].Activity.Name == "call." + target, $"Wrong lowered call at {call.Span}");
        }
        CallSite(id, main.Result, "Demo.Id_of_int");
        Check(semantic.GetCall(id)!.Binding is { Name: "Id", TypeArgument: "int", Inferred: true,
            Arguments: [{ Type: "int", ParameterType: "int", IsReceiver: false }] }, "Wrong substitution");
        if (!project)
        {
            var get = Use(tree, "Get");
            CallSite(get, main.Steps[main.Result - 1].Activity.Inputs.Single(), "Demo.Foo.Get");
            Check(get.Span == span && semantic.GetCall(get)!.Binding is
                { Name: "Get", DeclaringType: "Foo", ReceiverType: "Foo" }, "Wrong receiver occurrence");
        }
        return compilation.Model;
    }

    private static void Reopen(EntryPackage package, byte[] expected, string label,
        (int Input, object Answer)[] cases)
    {
        var model = new CheckedModel(package, Owned);
        var json = package.Write();
        Check(json.SequenceEqual(expected), $"{label} differs from direct model");
        var text = ModelText.Write(model);
        var compact = CompactModel.Write(model);
        foreach (var (format, saved) in new[] {
            ("JSON", new CheckedModel(EntryPackage.Read(json), Owned)),
            ("text", ModelText.Read(text, Owned)),
            ("compact", CompactModel.Read(compact, Owned)) })
        {
            Check(saved.Package.Write().SequenceEqual(expected) && ModelText.Write(saved).SequenceEqual(text) &&
                CompactModel.Write(saved).SequenceEqual(compact), $"{label} changed through {format}");
            var runner = new EntryRunner(saved.Package.Link([Entry], [])[Entry],
                (_, _) => throw new InvalidOperationException("Unexpected host call"));
            foreach (var (n, answer) in cases)
            foreach (bool prepared in new[] { false, true })
            {
                object actual;
                try { actual = prepared ? runner.Run([n]) : runner.RunChecked([n]); }
                catch (Exception error) when (ScalarRunner.Classify(error) is { } failure) { actual = failure; }
                Check(answer.Equals(actual), $"{label} {format} prepared={prepared} input {n}: expected {answer}, got {actual}");
            }
        }
    }

    // Source coordinates belong to the exact build. The model alone must
    // reproduce the fault, even with no source report or library available.
    private static void FaultOrigins()
    {
        const string rate = "Rates.PerUnit";
        var direct = new EntryPackage([
            new(Entry, Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Apply, "call.Rates.PerUnit", "int", [1], [], [])
            ], 2)),
            new(rate, Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Constant, "Const", "int", [], [], [], Literal: 84),
                new(3, Form.Apply, "Div", "int", [2, 1], [], [])
            ], 3))
        ], [Entry, rate]);
        var app = new Document("Demo", [MainFunction(new Call("PerUnit", [new Name("n")]))], ["Rates"]);
        var lib = new Document("Rates", [new Function("int", "PerUnit", [new("int", "count")],
            new Binary(new Number(84), TokenKind.Slash, new Name("count")), Visibility: Access.Public)]);
        var parsed = new GiveCompilation([
            Read("namespace Demo; import Rates; public int main(int n){return PerUnit(n);}", "app/Main.gv"),
            Read("namespace Rates; public int PerUnit(int count){return 84/count;}", "lib/Main.gv")
        ]);
        var built = new GiveCompilation([app.ToSyntaxTree("app/Main.gv"), lib.ToSyntaxTree("lib/Main.gv")]);
        var expected = direct.Write();
        (int, object)[] cases = [(0, ScalarFailure.DivisionByZero), (7, 12), (-5, -16)];
        Reopen(direct, expected, "direct rates", cases);
        foreach (var (current, other) in new[] { (parsed, built), (built, parsed) })
        {
            Check(current.Diagnostics.IsEmpty, string.Join(" ", current.Diagnostics));
            var package = current.Package!;
            var report = GiveCallSafety.AnalyzeSource(package, Entry, [new(0, 0)]);
            Check(report.Report.Verdict == SafetyVerdict.Witness, report.Report.UnknownReason ?? "Expected division witness");
            Check(report.TryGetPath(package, 0, out var path) && path is
                [{ Method: Entry, Slot: 2 }, { Method: rate, Slot: 3 }] &&
                !report.TryGetPath(other.Package!, 0, out _), "Lost or stale call path");
            static string Slice(CallSourceSite site) => site.Source.Text.Substring(site.Span.Start, site.Span.Length);
            Check(ReferenceEquals(path[0].Source, current.Documents[0].SourceText) && Slice(path[0]) == "PerUnit(n)" &&
                ReferenceEquals(path[1].Source, current.Documents[1].SourceText) &&
                Slice(path[1]) == (current == parsed ? "84/count" : "84 / count"), "Wrong division location");
            Reopen(package.Model, expected, current == parsed ? "parsed rates" : "constructed rates", cases);
        }
    }

    private static void InvalidModels()
    {
        static void Reject(string label, Action read, string reason)
        {
            string Failure()
            {
                try { read(); }
                catch (InvalidDataException error) { return error.Message; }
                throw new Exception($"Accepted {label}");
            }
            string message = Failure();
            Check(message.Contains(reason, StringComparison.Ordinal) && Failure() == message, $"{label}: {message}");
        }

        var model = new CheckedModel(DirectModel(1, false, false), Owned);
        string json = Encoding.UTF8.GetString(model.Package.Write());
        Reject("missing callee", () => EntryPackage.Read(Encoding.UTF8.GetBytes(
            json.Replace("call.Demo.Foo.Get", "call.Demo.Foo.Missing"))), "Missing definition");
        // Change only the caller's record, leaving the member signature intact.
        string mismatch = json.Replace("\"Record\",\"type\":\"record.Foo.value.int@unit.Demo\"",
            "\"Record\",\"type\":\"record.Foo.value.int@unit.Other\"");
        Reject("wrong receiver owner", () => EntryPackage.Read(Encoding.UTF8.GetBytes(mismatch)), "call.Demo.Foo.Get");
        string text = Encoding.UTF8.GetString(ModelText.Write(model));
        Reject("wrong argument", () => ModelText.Read(Encoding.UTF8.GetBytes(
            text.Replace("Id_of_int(%3)", "Id_of_int(%2)")), Owned), "Invalid operation");
        var compact = CompactModel.Write(model);
        Reject("truncated compact", () => CompactModel.Read(compact.AsSpan(0, compact.Length - 1), Owned), "Truncated");
    }

    public static void Lowering()
    {
        int before = checks;
        foreach (var (increment, extra, project) in new[] { (1, false, false), (2, false, false),
            (1, true, false), (1, true, true) })
        {
            var record = ChangeLiteral(Foo, increment);
            var instance = Instance;
            string source = Demo.Replace("value + 1", $"value + {increment}");
            string receiver = "Foo(n)";
            if (extra)
            {
                record = record with { Fields = record.Fields.Add(new("int", "extra")) };
                instance = instance with { Arguments = [new Name("n"), new Binary(new Number(10), TokenKind.Slash, new Name("n"))] };
                source = source.Replace("int value;", "int value; int extra;");
                receiver = "Foo(n, 10 / n)";
            }
            Expression argument = project ? new Field(instance, "value") : Getter with { Receiver = instance };
            var document = new Document("Demo", [record, Identity, MainFunction(new Call("Id", [argument]))]);
            string spelling = receiver + (project ? ".value" : ".Get()");
            var parsed = Lower(Read(source.Replace("Foo(n).Get()", spelling)), false, spelling, project);
            var constructed = Lower(document.ToSyntaxTree("Demo.gv"), true, spelling, project);
            var direct = DirectModel(increment, extra, project);
            var expected = direct.Write();
            object AtBoundary(int n) => project ? n :
                n > int.MaxValue - increment ? ScalarFailure.Overflow : n + increment;
            (int, object)[] cases = [
                (int.MinValue, project ? int.MinValue : int.MinValue + increment),
                (0, project ? 0 : extra ? ScalarFailure.DivisionByZero : increment),
                (7, project ? 7 : 7 + increment),
                (int.MaxValue - 1, AtBoundary(int.MaxValue - 1)),
                (int.MaxValue, AtBoundary(int.MaxValue))
            ];
            foreach (var (name, package) in new[] { ("parsed", parsed), ("constructed", constructed), ("direct", direct) })
                Reopen(package, expected, $"{name} {spelling} +{increment}", cases);
        }
        FaultOrigins();
        InvalidModels();
        Console.WriteLine($"PASS {checks - before} lowering and model checks");
    }
}
