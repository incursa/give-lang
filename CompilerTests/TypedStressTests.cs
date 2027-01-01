// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Exercise typed source against hand-written v0 programs and explicit scheduling witnesses.</summary>
public static class TypedStressTests
{
    private const string Orders = """
        type OrderId(int);
        type CustomerId(int);
        int main() {
            var n = 9;
            var key = OrderId(n);
            var delay = read(sensor);
            var pair = Pick(key, delay);
            var raw = value(pair);
            var save = write(log, raw);
            return save;
        }
        OrderId Pick(OrderId x, int late) {
            var gate = check(late);
            var unpack = value(x);
            var answer = OrderId(unpack);
            return answer;
        }
        """;

    public static void Test()
    {
        Calls();
        SiblingCalls();
        Settlement();
        Guards();
        Publication();
        Rejections();
        ContextualNames();
    }

    private static Function Entry(Step[] body, string result, bool serial = false) =>
        new("main", [], body, new() { ["result"] = result }) { Serial = serial };

    private static Source OrdersOracle(bool caller, bool helper) => new([
        Entry([
            new("n", "const", Value: 9),
            new("key", "copy", ["n"]),
            new("delay", "read", Resource: "sensor"),
            new("pair", "call", ["key", "delay"], Function: "Pick"),
            new("raw", "copy", ["pair.result"]),
            new("save", "write", ["raw"], Resource: "log")
        ], "save", caller),
        new Function("Pick", ["x", "late"], [
            new("gate", "check", ["late"]),
            new("unpack", "copy", ["x"]),
            new("answer", "copy", ["unpack"])
        ], new() { ["result"] = "answer" }) { Serial = helper }
    ]);

    private static void Calls()
    {
        var original = SyntaxTree.ParseText(Orders, "orders.msf");
        var twice = new Compilation(SyntaxTree.ParseText(Orders.Replace("return save;", "return write(log,raw);"))).Emit();
        Require(twice.Success && twice.Graph!.Nodes.Count(n => n.Op == "write") == 2,
            "A distinct return call must not reuse the earlier write.");
        int main = Orders.IndexOf("int main", StringComparison.Ordinal);
        int pick = Orders.IndexOf("OrderId Pick", StringComparison.Ordinal);
        foreach (bool caller in new[] { false, true })
        foreach (bool helper in new[] { false, true })
        {
            var tree = original.WithChanges([
                new(new(main, 0), caller ? "serial " : ""),
                new(new(pick, 0), helper ? "serial " : "")
            ]);
            var graph = Differential(tree, OrdersOracle(caller, helper));
            var model = SemanticModel.Create(tree);
            int use = tree.SourceText.Text.IndexOf("OrderId(unpack)", StringComparison.Ordinal);
            Require(model.GetSymbolInfo(use) == new SymbolInfo("OrderId", SymbolKind.Type, tree.Root.Types[0].Name.Span),
                "edited constructor no longer points to its type");
            var unpack = graph.Nodes.Single(n => n.Id == "main/pair/unpack");
            Require(unpack.Success.Contains("main/pair/gate") == helper,
                "only serial on the helper may sequence its siblings");
            var observed = Simulator.Execute(graph, []).Observation;
            Require(observed.Failures is [{ Id: "main/pair/gate" }], "lost helper validation failure");
            if (!caller && !helper)
            {
                Require(observed.Values["result"] == 9 && observed.World["log"] == 9, "lost independent result");
                // The write can happen before the unrelated argument is even read.
                var early = Simulator.Execute(graph, ["main/delay"], [
                    "main/n", "main/key", "main/pair/unpack", "main/pair/answer", "main/raw",
                    "main/save", "main/delay", "main/pair/gate"
                ]);
                Require(early.Observation.World["log"] == 9 && early.Observation.Failures is [{ Id: "main/delay" }],
                    "unavailable argument blocked an independent output");
            }
            else Require(observed.Values.Count == 0 && !observed.World.ContainsKey("log"),
                "failed serial predecessor permitted a write");
        }
        Require(original.ToFullString() == Orders && original.Root.Functions.All(f => f.SerialKeyword == null),
            "editing serial modifiers changed the original snapshot");
    }

    private static void SiblingCalls()
    {
        // Reordering disjoint helper calls only changes permission when the caller opts in.
        const string left = "var l=Left();";
        const string right = "var r=Right();";
        const string helpers = """
            int Left(){var a=read(alpha);return a;}
            int Right(){var b=read(beta);return b;}
            """;
        var l = new Step("l", "call", Function: "Left");
        var r = new Step("r", "call", Function: "Right");
        foreach (bool reversed in new[] { false, true })
        foreach (bool serial in new[] { false, true })
        {
            string calls = reversed ? right + left : left + right;
            string text = (serial ? "serial " : "") + "int main(){" + calls + "return r;}" + helpers;
            var graph = Differential(SyntaxTree.ParseText(text), new([
                Entry(reversed ? [r, l] : [l, r], "r.result", serial),
                new("Left", [], [new("a", "read", Resource: "alpha")], new() { ["result"] = "a" }),
                new("Right", [], [new("b", "read", Resource: "beta")], new() { ["result"] = "b" })
            ]));
            var run = Simulator.Execute(graph, ["main/l/a"]);
            Require(run.Trace[0].Eligible.Length == (serial ? 1 : 2), "unexpected sibling ordering");
            Require(run.Observation.Values.ContainsKey("result") == (!serial || reversed),
                "unrelated sibling failure blocked a permitted result");
        }
    }

    private static void Settlement()
    {
        // A failed read settles the resource. Only serial permission also requires its success.
        Step[] body = [
            new("x", "const", Value: 3), new("first", "read", Resource: "db"),
            new("second", "write", ["x"], Resource: "db")
        ];
        const string steps = "var x=3; var first=read(db); var second=write(db,x);";
        foreach (bool serial in new[] { false, true })
        {
            string prefix = serial ? "serial " : "";
            var oracle = new Source([Entry(body, "second", serial)]);
            var graph = Differential(SyntaxTree.ParseText(prefix + "int main(){" + steps + "return second;}"), oracle);
            var legacy = prefix + "fn main(){" + steps.Replace("var ", "let ") + "return{result=second};}";
            Differential(SyntaxTree.ParseText(legacy), oracle);
            var write = graph.Nodes[^1];
            Require(write.Order.Contains("main/first") && write.Success.Contains("main/first") == serial,
                "resource order and success were conflated");
            var run = Simulator.Execute(graph, ["main/first"]);
            Require(run.Observation.World.ContainsKey("db") == !serial, "wrong write after failed read");
        }
        var block = SyntaxTree.ParseText("int main(){serial tx {" + steps + "} return second;}");
        var grouped = Differential(block, new([Entry([new("tx", "serial", Body: body)], "second")]));
        Require(Simulator.Execute(grouped, ["main/tx/first"]).Observation.World.Count == 0,
            "serial block leaked a write");
    }

    private static void Guards()
    {
        const string text = """
            serial int main(){
                var zero=0;
                if choose(zero){var stop=fail();}else{var ready=read(status);}
                var save=write(log,zero);
                return save;
            }
            """;
        var graph = Differential(SyntaxTree.ParseText(text), new([Entry([
            new("zero", "const", Value: 0),
            new("choose", "if", ["zero"], Body: [new("stop", "fail")],
                Else: [new("ready", "read", Resource: "status")]),
            new("save", "write", ["zero"], Resource: "log")
        ], "save", true)]));
        var ok = Simulator.Execute(graph, []).Observation;
        Require(ok.Failures.Length == 0 && ok.World["log"] == 0, "skipped arm prevented serial progress");
        var failed = Simulator.Execute(graph, ["main/choose/ready"]).Observation;
        Require(failed.Effects is [{ Id: "main/choose/ready" }] && failed.Values.Count == 0,
            "selected arm failure permitted a serial successor");
    }

    private static void Publication()
    {
        const string text = """
            int main(){var p=Produce();var save=write(audit,p);return save;}
            serial int Produce(){var x=7;var late=fail();return x;}
            """;
        var source = new Source([
            Entry([new("p", "call", Function: "Produce"), new("save", "write", ["p.result"], Resource: "audit")], "save"),
            new Function("Produce", [], [new("x", "const", Value: 7), new("late", "fail")],
                new() { ["result"] = "x" }) { Serial = true }
        ]);
        var graph = Differential(SyntaxTree.ParseText(text), source);
        var early = Simulator.Execute(graph, [], ["main/p/x", "main/save", "main/p/late"]);
        Require(early.Observation.Values["result"] == 7 && early.Observation.Failures is [{ Id: "main/p/late" }],
            "serial helper imposed an implicit return barrier");

        const string disabled = """
            serial int main(){var x=7;var stop=fail();var p=Forward(x);return p;}
            int Forward(int x){return x;}
            """;
        var hidden = Differential(SyntaxTree.ParseText(disabled), new([
            Entry([new("x", "const", Value: 7), new("stop", "fail"), new("p", "call", ["x"], Function: "Forward")],
                "p.result", true),
            new("Forward", ["x"], [], new() { ["result"] = "x" })
        ]));
        Require(Simulator.Execute(hidden, []).Observation.Values.Count == 0, "disabled alias escaped serial main");
    }

    private static void Rejections()
    {
        var clean = SyntaxTree.ParseText(Orders, "orders.msf");
        // Text-only changes can switch nominal types without changing any integer payload.
        foreach (var (from, to) in new (string, string)[]
        {
            ("key = OrderId(n)", "key = CustomerId(n)"),
            ("Pick(OrderId x", "Pick(CustomerId x"),
            ("OrderId Pick", "CustomerId Pick"),
            ("Pick(key, delay)", "Pick(n, delay)"),
            ("OrderId(unpack)", "OrderId(x)"),
            ("value(pair)", "value(n)"),
            ("write(log, raw)", "write(log, pair)"),
            ("check(late)", "check(x)"),
            ("return save;", "return key;")
        })
        {
            int at = Orders.IndexOf(from, StringComparison.Ordinal);
            var invalid = clean.WithChanges([new(new(at, from.Length), to)]);
            Reject(invalid, "MS3");
            var repaired = invalid.WithChanges([new(new(at, to.Length), from)]);
            Require(repaired.ToFullString() == Orders && new Compilation(repaired).Emit().Success,
                $"failed to recover from {to}");
        }

        Reject(SyntaxTree.ParseText("int main(){var r=UnknownExternal();return r;}"), "MS3");
        Reject(SyntaxTree.ParseText(Orders + " fn legacy(){return{};}"));
        Require(new Compilation(SyntaxTree.ParseText(Orders + " type Late(int);")).Emit().Success,
            "A declaration following a function must be visible.");
        Reject(SyntaxTree.ParseText(Orders + " type OrderId(int);"), "MS3");
        Reject(SyntaxTree.ParseText(Orders.Replace("CustomerId(int)", "CustomerId(OrderId)")));
        Reject(SyntaxTree.ParseText(Orders.Replace("value(pair)", "value(pair.result)")), "MS3");
        Reject(SyntaxTree.ParseText(Orders.Replace("OrderId(int)", "OrderId(int")));
        Reject(SyntaxTree.ParseText(Orders.Replace("int late", "int late,")));
        // Direct calls are valid here, but the nominal value must still be unwrapped.
        Reject(SyntaxTree.ParseText(Orders.Replace("return save;", "return write(log,pair);")), "MS3040");
        Reject(SyntaxTree.ParseText(Orders.Replace("var key", "let key")));
        Reject(SyntaxTree.ParseText(Orders.Replace("Pick(key", "call Pick(key")));
        Reject(SyntaxTree.ParseText(Orders.Replace("int main", "serial serial int main")));
        Reject(SyntaxTree.ParseText(Orders + "\ud800"), "MS1");

        // Each proper prefix omits the entry point or helper, or ends inside a declaration.
        for (int i = 0; i < Orders.Length; i++)
            Reject(clean.WithChanges([new(new(i, Orders.Length - i), "")]));
        Require(clean.ToFullString() == Orders && new Compilation(clean).Emit().Success, "prior snapshot damaged");
    }

    private static void ContextualNames()
    {
        foreach (string name in new[] { "type", "var" })
        {
            string prefix = $"type {name}(int); int main(){{var n=1;var id={name}(n);var p=Echo(id);var raw=value(p);return raw;}}";
            var ordinary = SyntaxTree.ParseText(prefix + $"{name} Echo({name} x){{return x;}}");
            Reject(ordinary);
            Reject(ordinary.WithChanges([new(new(prefix.Length, 0), "serial ")]));
            Reject(SyntaxTree.ParseText($"type {name}(int); int main(){{var n=1;return n;}}"), "MS3");

            // The same spelling remains legal for a legacy function, local, parameter and port.
            string legacy = $"fn main(){{let {name}=1;let p=call {name}({name});return{{result=p.{name}}};}}" +
                $"fn {name}({name}){{return{{{name}={name}}};}}";
            Differential(SyntaxTree.ParseText(legacy), new([
                Entry([new(name, "const", Value: 1), new("p", "call", [name], Function: name)], $"p.{name}"),
                new(name, [name], [], new() { [name] = name })
            ]));
        }
    }

    private static void Reject(SyntaxTree tree, string? phase = null)
    {
        var result = new Compilation(tree).Emit();
        string text = tree.SourceText.Text;
        if (result.Source != null || result.Graph != null || result.Diagnostics.IsEmpty ||
            (phase != null && !result.Diagnostics.Any(d => d.Code.StartsWith(phase, StringComparison.Ordinal))))
            throw new InvalidOperationException($"Expected rejection ({phase}) for {text}");
        Require(tree.ToFullString() == text && result.Diagnostics.All(d => d.Span.End <= text.Length) &&
            tree.MissingTokens.All(t => t.IsMissing && t.Span.Length == 0 && t.Span.Start <= text.Length),
            "lossy typed recovery or out-of-range diagnostics");
    }

    private static Flow Differential(SyntaxTree tree, Source oracle)
    {
        var result = new Compilation(tree).Emit();
        if (!result.Success)
            throw new InvalidOperationException($"Rejected {tree.ToFullString()} with {string.Join(", ", result.Diagnostics)}");
        var graph = result.Graph!;
        Validation.CheckTranslation(oracle, graph);
        var roundTrip = Frontend.Parse(Format.Json(result.Source!));
        Require(roundTrip.Functions.Select(f => f.Serial).SequenceEqual(oracle.Functions.Select(f => f.Serial)),
            "serial flag changed in bound source or JSON");
        Validation.CheckTranslation(roundTrip, graph);
        Require(graph.Nodes.All(n => result.Locations.ContainsKey(n.Location)), "missing typed source location");
        foreach (var faults in Validation.FaultSets(graph, graph.Nodes.Length))
        {
            var expected = Reference.Evaluate(oracle, faults);
            bool complete = Simulator.Visit(graph, faults, 10000, run =>
            {
                if (!Compare.Equal(expected, run.Observation))
                    throw new InvalidOperationException($"Typed schedule differed from the v0 reference for {tree.ToFullString()} " +
                        $"with faults [{string.Join(',', faults)}] and schedule [{string.Join(',', run.Trace.Select(f => f.Id))}]");
                return true;
            });
            Require(complete, "typed schedule search truncated");
        }
        return graph;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
