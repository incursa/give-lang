// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Compiler.TextKind;

namespace Monad.Compiler;

public static class LibraryVerifierTests
{
    public static void Test()
    {
        Signatures();
        Parameters();
        PurityAndGuards();
        NestedArrays();
        CallbackSignatures();
        CallbackContracts();
        CallbackGuards();
        BinaryCallbackGuards();
        CompiledExports();
    }

    private static DataNode Parameter(int id, TextKind kind) =>
        new(id, "Parameter", kind, [], default) { Literal = id - 1 };

    private static LibraryFunction Replace(LibraryFunction function, int id, DataNode node) =>
        function with { Graph = function.Graph with { Nodes = function.Graph.Nodes.SetItem(id - 1, node) } };

    private static void Reject(LibraryFunction function, string scenario)
    {
        try { DataVerifier.VerifyLibrary(function); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Library verifier accepted {scenario}");
    }

    private static void Signatures()
    {
        var constant = new LibraryFunction("Zero", [], [], Int,
            new([new(1, "Const", Int, [], default) { Literal = 0 }], 1));
        DataVerifier.VerifyLibrary(constant);
        Reject(null!, "null function");
        Reject(constant with { Graph = null! }, "null graph");
        Reject(constant with { Graph = new(default, 1) }, "uninitialized node list");
        Reject(constant with { Graph = new([], 0) }, "implicit result without parameters");
        Reject(constant with { Graph = new([null!], 1) }, "null node");
        Reject(constant with { ReturnKind = (TextKind)99 }, "unknown return kind");
        Reject(constant with { ReturnKind = Text }, "result type mismatch");
        Reject(constant with { ParameterNames = default }, "uninitialized names");
        Reject(constant with { ParameterKinds = default }, "uninitialized parameter types");
        Reject(constant with { ParameterNames = ["n"] }, "name without a kind");
        Reject(constant with { ParameterKinds = [Int] }, "kind without a name");

        string longest = new('a', 200);
        var identity = new LibraryFunction(longest, [longest.ToUpperInvariant()], [Text], Text,
            new([Parameter(1, Text)], 1));
        DataVerifier.VerifyLibrary(identity);
        foreach (string name in new[] { null!, "", "1x", "x.y", "a\0", "é", "\ud800", "x\n", "return", longest + "b" })
        {
            Reject(identity with { Name = name }, $"invalid export name '{name}'");
            Reject(identity with { ParameterNames = [name] }, $"invalid parameter name '{name}'");
        }

        static LibraryFunction Many(int count) => new("Pick",
            [.. Enumerable.Range(1, count).Select(i => $"x{i}")],
            [.. Enumerable.Repeat(Int, count)], Int,
            new([.. Enumerable.Range(1, count).Select(i => Parameter(i, Int))], count));
        var limit = Many(32);
        DataVerifier.VerifyLibrary(limit);
        Reject(Many(33), "33 parameters");
        var full = limit.Graph.Nodes.AddRange(Enumerable.Range(33, 224)
            .Select(i => new DataNode(i, "Copy", Int, [i - 1], default)));
        DataVerifier.VerifyLibrary(limit with { Graph = new(full, 256) });
        Reject(limit with { Graph = new(full.Add(new(257, "Copy", Int, [256], default)), 257) },
            "257 slots including the parameter prefix");
    }

    private static void Parameters()
    {
        var flag = Parameter(1, Int) with { Span = new(20, 1) };
        var data = Parameter(2, Text) with { Span = new(29, 1) };
        var pair = new LibraryFunction("Pair", ["x", "X"], [Int, Text], Text, new([flag, data], 2));
        DataVerifier.VerifyLibrary(pair);
        Reject(pair with { ParameterNames = ["x", "x"] }, "duplicate parameter names");
        Reject(pair with { Graph = new([flag], 1), ReturnKind = Int }, "missing parameter");
        Reject(pair with { ParameterKinds = [Text, Text] }, "mismatched parameter kind");
        Reject(Replace(pair with { ParameterKinds = [(TextKind)77, Text] }, 1, flag with { Kind = (TextKind)77 }),
            "matching but undefined parameter kind");
        Reject(Replace(pair, 1, flag with { Op = "Const" }), "constant masquerading as the first parameter");
        Reject(pair with { Graph = new([flag, data, Parameter(3, Text)], 2) }, "unreachable extra parameter");

        foreach (var bad in new[]
        {
            data with { Id = 1 }, data with { Op = null! }, data with { Literal = null },
            data with { Literal = 0 }, data with { Literal = int.MaxValue }, data with { Kind = Bytes },
            data with { Inputs = default }, data with { Inputs = [1] }, data with { Resource = "rate" },
            data with { Guards = [1] }, data with { After = [1] }, data with { CallSites = [new(4, 3)] },
            data with { Span = new(29, 2) }
        })
            Reject(Replace(pair, 2, bad), $"malformed parameter {bad}");

        // The original data entry point is still text slot zero. A library
        // parameter must never be interpreted as that implicit input.
        RejectData(pair.Graph, "a library parameter");
    }

    private static void RejectData(DataGraph graph, string scenario)
    {
        try { DataVerifier.Verify(graph); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"The data profile accepted {scenario}");
    }

    private static void PurityAndGuards()
    {
        var implicitInput = new DataGraph([new(1, "Trim", Text, [0], default)], 1);
        DataVerifier.Verify(implicitInput);
        Reject(new("TrimValue", [], [], Text, implicitInput), "implicit text operand");
        var read = new DataNode(1, "ReadText", Text, [], default) { Resource = "rate" };
        DataVerifier.Verify(new([read], 1));
        Reject(new("Supplier", [], [], Text, new([read], 1)), "direct read");

        foreach (var kind in new[] { Int, Text, Bytes, Lines })
        {
            var yes = new DataNode(3, "Copy", kind, [2], default) { Guards = [1] };
            var no = new DataNode(4, "Copy", kind, [2], default) { Guards = [-1] };
            var select = new DataNode(5, "Select", kind, [1, 3, 4], default);
            // A serial prerequisite can cross arms. A value cannot escape
            // its guard without the corresponding Select.
            var final = new DataNode(6, "Copy", kind, [5], default) { After = [3, 4] };
            var graph = new DataGraph([Parameter(1, Int), Parameter(2, kind), yes, no, select, final], 6);
            var choose = new LibraryFunction("Choose", ["flag", "value"], [Int, kind], kind, graph);
            DataVerifier.VerifyLibrary(choose);
            DataVerifier.VerifyLibrary(Replace(choose, 5, select with { Inputs = [1, 2, 4] }));
            Reject(Replace(choose, 5, select with { Inputs = [1, 4, 3] }), "swapped arms");
            Reject(Replace(choose, 6, final with { Inputs = [4] }), "unguarded consumer of an arm");
            Reject(Replace(choose, 6, final with { After = [4, 4] }), "duplicate prerequisite");
            Reject(choose with { Graph = graph with { Result = 3 } }, "guarded return");
            Reject(choose with { Graph = graph with { Nodes = graph.Nodes.Add(read with { Id = 7, Guards = [1] }) } },
                "unused read behind a guard");
            foreach (int invalid in new[] { int.MinValue, -1, 0, 6, int.MaxValue })
            {
                Reject(Replace(choose, 6, final with { Inputs = [invalid] }), $"input slot {invalid}");
                Reject(Replace(choose, 6, final with { After = [invalid] }), $"After slot {invalid}");
            }
            foreach (int invalid in new[] { int.MinValue, 0, 3, int.MaxValue })
                Reject(Replace(choose, 3, yes with { Guards = [invalid] }), $"predicate {invalid}");
            foreach (int invalid in new[] { int.MinValue, -1, 0, 7, int.MaxValue })
                Reject(choose with { Graph = graph with { Result = invalid } }, $"result slot {invalid}");
        }
    }

    private static void NestedArrays()
    {
        foreach (var kind in new[] { Bytes, Lines })
        {
            var count = new DataNode(3, kind == Bytes ? "ByteCount" : "Count", Int, [2], default) { Guards = [1] };
            var copy = new DataNode(4, "Copy", kind, [2], default) { Guards = [1, 3] };
            var inner = new DataNode(5, "Select", kind, [3, 4, 2], default) { Guards = [1] };
            var outer = new DataNode(6, "Select", kind, [1, 5, 2], default) { After = [4] };
            var pick = new LibraryFunction("Pick", ["flag", "data"], [Int, kind], kind,
                new([Parameter(1, Int), Parameter(2, kind), count, copy, inner, outer], 6));
            DataVerifier.VerifyLibrary(pick);
            // Waiting for slot 4 cannot make its array available when the inner test is false.
            Reject(Replace(pick, 6, outer with { Inputs = [1, 4, 2] }), "bypassed inner selection");
            Reject(Replace(pick, 4, copy with { Guards = [3, 1] }), "predicate before enclosing guard");
            Reject(Replace(pick, 4, copy with { Guards = [-1, 3] }), "predicate from opposite arm");
        }
    }

    // Match both sides to the forged descriptor so a bad contract cannot
    // accidentally be rejected by an unrelated graph type mismatch.
    private static LibraryFunction Unary(ClrImport contract) =>
        new("Run", ["arg"], [contract.Input], contract.Output,
            new([Parameter(1, contract.Input),
                new(2, "ClrCall", contract.Output, [1], default) { Resource = contract.Name }], 2))
            { ClrImports = [contract] };

    private static void CallbackSignatures()
    {
        TextKind[] kinds = [Int, Text, Bytes, Lines];
        foreach (var input in kinds)
        foreach (var output in kinds)
        foreach (var effect in new[] { ClrEffect.Pure, ClrEffect.Read })
        {
            var contract = new ClrImport("ConvertValue", input, output, effect);
            DataVerifier.VerifyLibrary(Unary(contract));
            foreach (var second in kinds)
            {
                var binaryCall = new DataNode(3, "ClrCall", output, [1, 2], default) { Resource = contract.Name };
                var binary = new LibraryFunction("Run", ["a", "b"], [input, second], output,
                    new([Parameter(1, input), Parameter(2, second), binaryCall], 3))
                    { ClrImports = [contract with { SecondInput = second }] };
                DataVerifier.VerifyLibrary(binary);
                // Aliased arguments retain both positions. Each provider receives its own array copies.
                if (input == second)
                    DataVerifier.VerifyLibrary(Replace(binary, 3, binaryCall with { Inputs = [1, 1] }));
                else
                    Reject(Replace(binary, 3, binaryCall with { Inputs = [2, 1] }), $"reversed {input} and {second} callback arguments");
            }
        }
    }

    private static void CallbackContracts()
    {
        var parse = new ClrImport("JsonRate", Text, Int, ClrEffect.Pure);
        var run = Unary(parse);
        DataVerifier.VerifyLibrary(run with { ParameterNames = ["cancellationToken"] });
        foreach (var name in new[] { null!, "", "a.b", "int", "Trim", "ReadText", "cancellationToken", "Run", "arg" })
            Reject(Unary(parse with { Name = name }), $"invalid or colliding import '{name}'");
        Reject(Unary(parse with { Effect = (ClrEffect)91 }), "unknown callback effect");
        Reject(Unary(parse with { Input = (TextKind)99 }), "unknown callback input");
        Reject(Unary(parse with { Output = (TextKind)99 }), "unknown callback output");
        Reject(run with { ClrImports = [parse with { SecondInput = Text }] }, "missing second argument");
        Reject(run with { ClrImports = default }, "uninitialized import list");
        Reject(run with { ClrImports = [null!] }, "null import");
        Reject(run with { ClrImports = [] }, "undeclared call");
        Reject(run with { ClrImports = [parse, parse] }, "duplicate import");
        Reject(run with { ClrImports = [parse, parse with { Name = "Unused" }] }, "unused import");

        var call = run.Graph.Nodes[1];
        foreach (var bad in new[]
        {
            call with { Resource = null }, call with { Resource = "jsonRate" },
            call with { Inputs = [] }, call with { Inputs = [1, 1] },
            call with { Inputs = [0] }, call with { Inputs = [2] }, call with { Literal = 0 }
        })
            Reject(Replace(run, 2, bad), $"malformed callback {bad}");
        Reject(run with { ClrImports = [parse with { Input = Int }] }, "wrong callback input");
        Reject(run with { ClrImports = [parse with { Output = Text }] }, "wrong callback output");

        // The ordinary data profile forbids callbacks even on an unused, well-typed path.
        var trim = new DataNode(1, "Trim", Text, [0], default);
        RejectData(new([trim, call], 1), "unused callback");
        RejectData(new([trim, call with { Resource = null }], 1), "anonymous callback");
        RejectData(new([trim, call with { Kind = Text, Inputs = [0, 1] }], 2), "binary callback");
    }

    private static void CallbackGuards()
    {
        var fetch = new ClrImport("Fetch", Int, Text, ClrEffect.Read);
        var parse = new ClrImport("JsonRate", Text, Int, ClrEffect.Pure);
        var read = new DataNode(2, "ClrCall", Text, [1], default) { Resource = fetch.Name, Guards = [1] };
        var rate = new DataNode(3, "ClrCall", Int, [2], default) { Resource = parse.Name, Guards = [1] };
        var choose = new DataNode(4, "Select", Int, [1, 3, 1], default);
        var spare = read with { Id = 5, Guards = [-1], After = [4] };
        var graph = new DataGraph([Parameter(1, Int), read, rate, choose, spare], 4);
        var quote = new LibraryFunction("Quote", ["id"], [Int], Int, graph) { ClrImports = [parse, fetch] };
        DataVerifier.VerifyLibrary(quote);
        Reject(Replace(quote, 3, rate with { Guards = [-1] }), "callback input from the other arm");
        Reject(Replace(quote, 5, spare with { After = [5] }), "self-dependent dormant read");
        Reject(Replace(quote, 5, spare with { Resource = "Other" }), "undeclared dormant read");

        // Even when the result is the original argument, the callback ABI covers every graph node.
        var dead = quote with { Graph = graph with { Result = 1 } };
        DataVerifier.VerifyLibrary(dead);
        Reject(dead with { ParameterNames = ["cancellationToken"] }, "async parameter collision");
        Reject(dead with { ClrImports = [parse] }, "omitted dormant read");
    }

    private static void BinaryCallbackGuards()
    {
        var combine = new ClrImport("Combine", Bytes, Lines, ClrEffect.Read, Lines);
        var rows = new DataNode(4, "Copy", Lines, [3], default) { Guards = [1] };
        var call = new DataNode(5, "ClrCall", Lines, [2, 4], default)
            { Resource = combine.Name, Guards = [1], After = [4] };
        var select = new DataNode(6, "Select", Lines, [1, 5, 3], default);
        var graph = new DataGraph([Parameter(1, Int), Parameter(2, Bytes), Parameter(3, Lines), rows, call, select], 6);
        var run = new LibraryFunction("Run", ["flag", "raw", "rows"], [Int, Bytes, Lines], Lines, graph)
            { ClrImports = [combine] };
        DataVerifier.VerifyLibrary(run);

        // After waits for slot 4 to settle but cannot expose a skipped array to the callback.
        Reject(Replace(run, 5, call with { Guards = [] }), "second argument outside its guard");
        Reject(Replace(run, 5, call with { Inputs = [2, 4, 1] }), "extra callback argument");
        foreach (int slot in new[] { int.MinValue, -4, 0, 2, 5, 6, int.MaxValue })
            Reject(Replace(run, 5, call with { Inputs = [2, slot] }), $"invalid second argument slot {slot}");
        Reject(run with { ClrImports = [combine with { SecondInput = null }] }, "binary call to unary callback");
        Reject(run with { ClrImports = [combine with { SecondInput = Bytes }] }, "wrong second argument kind");
        Reject(run with { ClrImports = [combine with { SecondInput = (TextKind)99 }] }, "unknown second input kind");
    }

    private static void CompiledExports()
    {
        const string source = """
            /* 🧾 */ int Base(){return -2147483648;}
            int Scale(int n){return n*3;}
            int Price(int qty,int divisor){
                if(qty){var x=Scale(qty);return x;}else{return qty/divisor;}
            }
            serial text Show(int qty,text note){
                var units=Price(qty,qty);var label=FormatInt(units);var full=Concat(label,note);return full;
            }
            bytes Identity(bytes raw){return raw;}
            lines Clean(lines rows){var clean=TrimLines(rows);return clean;}
            """;
        var result = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText(source), ["Show", "Clean", "Identity", "Price", "Base"]);
        if (!result.Diagnostics.IsEmpty || result.Functions.Length != 5)
            throw new InvalidOperationException($"Unexpected library analysis: {string.Join(", ", result.Diagnostics)}");
        foreach (var export in result.Functions)
        {
            DataVerifier.VerifyLibrary(export);
            for (int i = 0; i < export.ParameterNames.Length; i++)
            {
                var parameter = export.Graph.Nodes[i];
                if (source.Substring(parameter.Span.Start, parameter.Span.Length) != export.ParameterNames[i])
                    throw new InvalidOperationException($"Lost parameter declaration in {export.Name}");
            }
            foreach (var node in export.Graph.Nodes)
            {
                if (node.Op == "Parameter")
                    Reject(Replace(export, node.Id, node with { Literal = node.Id }), "one-based parameter index");
                for (int i = 0; i < node.Inputs.Length; i++)
                    Reject(Replace(export, node.Id, node with { Inputs = node.Inputs.SetItem(i, 0) }),
                        $"slot zero in {export.Name} {node.Op} operand {i}");
            }
        }
    }
}
