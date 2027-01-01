// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

public static class EffectAnalysisTests
{
    public static void Test()
    {
        BranchesAndCalls();
        PrimitiveEffects();
        NominalCopies();
        LargeBodiesAndCalls();
        InvalidInputs();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Function Definition(string name, params Step[] steps) => new(name, [], steps, []);

    private static void Expect(FunctionEffectSummary summary, string[] reads, string[] writes,
        bool mayFail, bool opaque = false, bool serial = false)
    {
        Require(summary.MayRead.SequenceEqual(reads) && summary.MayWrite.SequenceEqual(writes)
            && summary.MayFail == mayFail && summary.Opaque == opaque && summary.Serial == serial,
            $"Unexpected effects for {summary.Function}: {Format.Json(summary)}");
    }

    private static void BranchesAndCalls()
    {
        var tree = SyntaxTree.ParseText("""
            fn main() {
                let zero = 0;
                serial side {
                    if gate(zero) {
                        let x = call left();
                    } else {
                        par other {
                            let y = call right();
                            let again = call right();
                        }
                    }
                }
                return {};
            }
            fn left() {
                let a = read(z);
                let shared = call leaf();
                return {};
            }
            fn right() {
                let a = read(Z);
                let b = write(log,a);
                let shared = call leaf();
                return {};
            }
            fn leaf() {
                let item = read(db);
                let save = write(db,item);
                return {};
            }
            fn unused() { let other = read(unrelated); return {}; }
            """);
        Require(tree.Diagnostics.IsEmpty, "Effect fixture did not parse.");
        var source = Binder.Bind(tree.Root).Source ?? throw new InvalidOperationException("Effect fixture did not bind.");
        var results = EffectAnalysis.Analyze(source);
        Require(results.Select(s => s.Function).SequenceEqual(["leaf", "left", "main", "right", "unused"]),
            "Function order or unused helper changed.");
        Expect(results[0], ["db"], ["db"], true);
        Expect(results[1], ["db", "z"], ["db"], true);
        Expect(results[2], ["Z", "db", "z"], ["db", "log"], true);
        Expect(results[3], ["Z", "db"], ["db", "log"], true);
        Expect(results[4], ["unrelated"], [], true);
        var reordered = new Source([.. source.Functions.Reverse()]);
        Require(Format.Json(results) == Format.Json(EffectAnalysis.Analyze(reordered)),
            "Declaration order changed serialized summaries.");
    }

    private static void PrimitiveEffects()
    {
        var one = new Step("x", "const", Value: 1);
        var source = new Source([
            Definition("main", new Step("data", "read", Resource: "inbox"),
                new Step("send", "call", Function: "external")),
            Definition("external", one, new Step("publish", "opaque", ["x"])) with { Serial = true },
            Definition("pure", one, new Step("sum", "add", ["x", "x"]), new Step("id", "copy", ["sum"])),
            Definition("writer", one, new Step("save", "write", ["x"], Resource: "db")),
            Definition("reader", new Step("load", "read", Resource: "db")),
            Definition("guard", one, new Step("verify", "check", ["x"])),
            Definition("stop", new Step("reject", "fail")),
            Definition("empty") with { Serial = true }
        ]);
        var results = EffectAnalysis.Analyze(source).ToDictionary(s => s.Function);
        Expect(results["main"], ["inbox"], [], true, opaque: true);
        Expect(results["external"], [], [], true, opaque: true, serial: true);
        Expect(results["pure"], [], [], false);
        Expect(results["reader"], ["db"], [], true);
        Expect(results["writer"], [], ["db"], true);
        Expect(results["guard"], [], [], true);
        Expect(results["stop"], [], [], true);
        Expect(results["empty"], [], [], false, serial: true);

        source.Functions[0].Body[0] = new("data", "read", Resource: "newName");
        Expect(results["main"], ["inbox"], [], true, opaque: true);
        Expect(EffectAnalysis.Analyze(source).Single(s => s.Function == "main"), ["newName"], [], true, opaque: true);
    }

    private static void NominalCopies()
    {
        // The typed profile erases both nominal construction and explicit extraction to copy.
        var source = Frontend.Parse("""
            {"functions":[
              {"name":"main","parameters":[],"body":[
                {"id":"raw","op":"const","value":7},
                {"id":"order","op":"copy","args":["raw"]},
                {"id":"send","op":"call","function":"ProcessOrder","args":["order"]}
              ],"returns":{"result":"send.result"}},
              {"name":"ProcessOrder","serial":true,"parameters":["order"],"body":[
                {"id":"raw","op":"copy","args":["order"]},
                {"id":"save","op":"write","resource":"audit","args":["raw"]}
              ],"returns":{"result":"save"}}
            ]}
            """);
        var results = EffectAnalysis.Analyze(source);
        Expect(results[0], [], ["audit"], true, serial: true);
        Expect(results[1], [], ["audit"], true);
    }

    private static void LargeBodiesAndCalls()
    {
        // Before expansion checks, a chain with two calls per level has exponentially
        // many occurrences. Analysis needs only the definitions and distinct call edges.
        const int depth = 10000;
        var functions = new Function[depth + 1];
        for (int i = 0; i < depth; i++)
            functions[i] = Definition(i == 0 ? "main" : $"h{i}",
                new Step("first", "call", Function: $"h{i + 1}"),
                new Step("second", "call", Function: $"h{i + 1}"));
        functions[depth] = Definition($"h{depth}", new Step("check", "fail"));
        var source = new Source(functions);
        var results = EffectAnalysis.Analyze(source);
        Require(results.Length == functions.Length && results.All(s => s.MayFail),
            "Lost transitive failure in a deep call chain.");
        functions[depth] = Definition($"h{depth}", new Step("again", "call", Function: "main"));
        Reject(source);

        Step[] body = [new("load", "read", Resource: "db")];
        for (int i = 0; i < depth; i++) body = [new($"s{i}", "serial", Body: body)];
        Expect(EffectAnalysis.Analyze(new Source([Definition("main", body)])).Single(), ["db"], [], true);

        // A compact, aliased DTO can also represent exponentially many nested paths.
        Step[] shared = [new("external", "opaque", ["x"])];
        for (int i = 0; i < 64; i++) shared = [new($"b{i}", "if", ["x"], Body: shared, Else: shared)];
        var aliased = Definition("main", new Step("x", "const", Value: 0), shared[0]);
        Expect(EffectAnalysis.Analyze(new Source([aliased])).Single(), [], [], true, opaque: true);
    }

    private static void InvalidInputs()
    {
        Reject(new Source([Definition("main"), Definition("unused", new Step("x", "unmodeled"))]));
        Reject(new Source([Definition("main", new Step("x", "call", Function: "unknown"))]));
        Reject(new Source([Definition("main", new Step("x", "read"))]));
        Reject(new Source([Definition("main"), Definition("main")]));
        var cyclic = new Step[1];
        cyclic[0] = new("cycle", "par", Body: cyclic);
        Reject(new Source([Definition("main", cyclic)]));
    }

    private static void Reject(Source source)
    {
        try { EffectAnalysis.Analyze(source); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Unsafe summary accepted for a malformed input.");
    }
}
