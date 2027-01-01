// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

public static class LibraryCompilerTests
{
    public static void Test()
    {
        Signatures();
        ControlFlow();
        VariableLimit();
        InvalidExports();
        Limits();
        ProgramCompatibility();
        Callbacks();
        CallbackSignatures();
        BinaryCallbacks();
        InvalidCallbacks();
        CallbackLimits();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static LibraryAnalysis Analyze(string source, ImmutableArray<string> exports, ImmutableArray<ClrImport> imports)
    {
        var tree = SyntaxTree.ParseText(source);
        return imports.IsDefault ? DataCompiler.AnalyzeLibrary(tree, exports) :
            DataCompiler.AnalyzeLibrary(tree, exports, imports);
    }

    private static ImmutableArray<LibraryFunction> Good(string text, ImmutableArray<string> exports,
        ImmutableArray<ClrImport> imports = default)
    {
        var result = Analyze(text, exports, imports);
        Require(result.Diagnostics.IsEmpty, string.Join(", ", result.Diagnostics.Take(4)));
        Require(result.Functions.Select(f => f.Name).SequenceEqual(exports), "Export order changed.");
        foreach (var function in result.Functions)
        {
            DataVerifier.VerifyLibrary(function);
            for (int i = 0; i < function.ParameterNames.Length; i++)
            {
                var node = function.Graph.Nodes[i];
                Require(node.Id == i + 1 && node.Op == "Parameter" && node.Literal == i &&
                    node.Kind == function.ParameterKinds[i] && node.Inputs.IsEmpty && node.Guards.IsEmpty &&
                    node.After.IsEmpty && node.CallSites.IsEmpty && node.Resource == null &&
                    text.Substring(node.Span.Start, node.Span.Length) == function.ParameterNames[i],
                    $"Incorrect parameter {i} on {function.Name}.");
            }
        }
        return result.Functions;
    }

    private static void Bad(string source, ImmutableArray<string> exports, string code, string? token = null,
        ImmutableArray<ClrImport> imports = default)
    {
        var result = Analyze(source, exports, imports);
        Require(result.Functions.IsEmpty && result.Diagnostics.Any(d => d.Code == code &&
                (token == null || source.Substring(d.Span.Start, d.Span.Length) == token)),
            $"Expected {code} at {token}, got {string.Join(", ", result.Diagnostics.Take(4))}");
        Require(result.Diagnostics.SequenceEqual(result.Diagnostics.OrderBy(d => d.Span.Start)),
            "Library diagnostics must be in source order.");
    }

    private static void Signatures()
    {
        const string source = """
            /* 🌱 */ lines Rows(int count, text label, bytes data, lines rows){return rows;}
            bytes Encode(text value){var b=Utf8(value);return b;}
            int main(){return -2147483648;}
            text Format(int n){var t=FormatInt(n);return t;}
            text format(text x){return x;}
            """;
        var exports = Good(source, ["main", "Format", "Rows", "Encode", "format"]);
        var zero = exports[0];
        Require(zero.ReturnKind == TextKind.Int && zero.ParameterNames.IsEmpty && zero.ParameterKinds.IsEmpty &&
            zero.Graph.Result == 1 && zero.Graph.Nodes is [{ Op: "Const", Literal: int.MinValue }],
            "Zero-argument export gained an implicit input.");
        var rows = exports[2];
        Require(rows.ParameterNames.SequenceEqual(["count", "label", "data", "rows"]) &&
            rows.ParameterKinds.SequenceEqual([TextKind.Int, TextKind.Text, TextKind.Bytes, TextKind.Lines]) &&
            rows.ReturnKind == TextKind.Lines && rows.Graph.Nodes.Length == 4 && rows.Graph.Result == 4,
            "Identity return or signature was lost.");
        Require(exports[1].ReturnKind == TextKind.Text && exports[3].ReturnKind == TextKind.Bytes &&
            exports[3].Graph.Nodes[1].Inputs.SequenceEqual([1]) && exports[4].Graph.Result == 1,
            "The export graphs shared slots or used an implicit text input.");
    }

    private static void VariableLimit()
    {
        const string source = "int Fresh(int elapsed,int limit){if(elapsed < limit){return 1;}else{return 0;}}";
        var graph = Good(source, ["Fresh"]).Single().Graph;
        var test = graph.Nodes.Single(n => n.Op == "Less");
        Require(test.Inputs.SequenceEqual(new[] { 1, 2 }) &&
            source.Substring(test.Span.Start, test.Span.Length) == "elapsed < limit",
            "A dynamic comparison must retain the two input slots and the full source span.");
        Bad(source.Replace("int limit", "text limit"), ["Fresh"], "MS5108", "limit");
        Bad(source.Replace("< limit", "< unknown"), ["Fresh"], "MS5105", "unknown");
    }

    private static void ControlFlow()
    {
        const string source = """
            int Price(int flag,int amount){
                if(flag){var adjusted=Compute(amount);return adjusted;}
                else{return amount/0;}
            }
            int Compute(int x){return x*12;}
            serial text Gate(text raw){
                var n=ParseInt(raw);
                var value=Price(n,n);
                return raw;
            }
            """;
        var exports = Good(source, ["Price", "Gate"]);
        var price = exports[0].Graph;
        Require(price.Nodes.Length == 7 && price.Result == 7 && price.Nodes[^1].Op == "Select" &&
            price.Nodes[^1].Inputs.SequenceEqual([1, 4, 6]), "Incorrect parameter or selected branch slot.");
        Require(price.Nodes[3].Inputs.SequenceEqual([2, 3]) && price.Nodes[3].Guards.SequenceEqual([1]) &&
            price.Nodes[5].Guards.SequenceEqual([-1]), "Guarded arithmetic lost its signed test.");
        var gate = exports[1].Graph;
        var mul = gate.Nodes.Single(n => n.Op == "Mul");
        Require(mul.CallSites.Select(s => source.Substring(s.Start, s.Length))
            .SequenceEqual(["Price(n,n)", "Compute(amount)"]), "Library inlining lost caller provenance.");
        Require(mul.After.SequenceEqual([2]) && mul.Guards.SequenceEqual([2]) &&
            gate.Nodes[^1].Op == "Copy" && gate.Nodes[^1].Inputs.SequenceEqual([1]) &&
            gate.Nodes[^1].After.SequenceEqual(Enumerable.Range(2, gate.Nodes.Length - 2)),
            "Serial completion omitted helper work or included a parameter.");
    }

    private static void InvalidExports()
    {
        const string valid = "int F(int n){return n;}";
        Bad(valid, default, "MS5203");
        Bad(valid, [], "MS5203");
        foreach (var badName in new[] { null!, "", "fn", "x.y", " F", "9bad", "café", "\ud800" })
            Bad(valid, ["F", badName], "MS5204");
        Bad(valid, ["F", "F"], "MS5205", "F");
        Bad(valid, ["F", "f"], "MS5206");
        Bad(valid + valid, ["F"], "MS5103", "F");
        Bad(valid + "text Hidden(){var r=ReadText(input.rate);return r;}", ["F"], "MS5200", "ReadText");
        Bad("text F(int n,text x){if(n){return x;}else{return ReadText(input.r);}}", ["F"], "MS5200", "ReadText");
        Bad(valid + "int Bad(){return missing;}", ["F"], "MS5105", "missing");
        Bad(valid + "int Spin(int n){var x=Spin(n);return x;}", ["F"], "MS5110", "Spin");
        Bad(valid + "text Wrong(int n){return n;}", ["F", "Wrong"], "MS5109", "n");
        Bad("/*\ud800*/" + valid, ["F"], "MS5114");
        var tree = SyntaxTree.ParseText("text F(text a){var b=Trim(");
        var broken = DataCompiler.AnalyzeLibrary(tree, ["F"]);
        Require(broken.Functions.IsEmpty && !tree.Diagnostics.IsEmpty &&
            broken.Diagnostics.SequenceEqual(tree.Diagnostics), "Library analysis changed parser diagnostics.");
    }

    private static void Limits()
    {
        static string Parameters(int count, string name = "Sum") => $"int {name}(" +
            string.Join(",", Enumerable.Range(0, count).Select(i => $"int x{i}")) + "){return x0;}";
        Good(Parameters(32), ["Sum"]);
        Bad(Parameters(33), ["Sum"], "MS5201", "x32");

        // A scalar expansion aliases every input to the same slot. A retained
        // call still needs a separate argument slot for each parameter.
        string arguments = string.Join(',', Enumerable.Repeat("n", 512));
        var file = new SourceText("namespace Wide;private " + Parameters(512, "PickFirst") +
            $"public int main(int n){{return PickFirst({arguments});}}", "Wide.gv");
        var tree = SyntaxTree.ParseGiveText(file);
        var scalar = DataCompiler.AnalyzeGive(tree);
        Require(scalar.Diagnostics.IsEmpty && scalar.Scalar != null &&
            Monad.MapExecution.ScalarRunner.RunChecked(scalar.Scalar, 17).Equals(17), "Private helper failed scalar expansion.");
        Require(DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion).Diagnostics.Any(d => d.Code == "MS5201"),
            "Legacy replay changed its parameter limit.");
        foreach (int width in new[] { 257, 512, 1025 })
        {
            var args = "n," + string.Join(',', Enumerable.Range(1, width - 1));
            var wideSource = new SourceText("namespace Wide;private " + Parameters(width, "Diff")
                .Replace("return x0;", $"return x0-x{width - 1};") +
                $"public int main(int n){{return Diff({args});}}", "Wide.gv");
            var bytes = new GivePackage([wideSource]).Model.Write();
            var model = Monad.Computation.EntryPackage.Read(bytes);
            Require(model.Write().SequenceEqual(bytes) && model.Definitions.Single(d => d.Name == "Wide.Diff")
                .Plan.Steps.Length == width + 1, "Lost wide argument slots.");
            var runner = new Monad.MapExecution.EntryRunner(model.Link(["Wide.main"], [])["Wide.main"],
                (_, _) => throw new Exception("Unexpected host"));
            Require(runner.Run([width]).Equals(1) && runner.RunChecked([0]).Equals(1 - width),
                "Wide helper selected the wrong argument.");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(wideSource));
            Require(result.Diagnostics.IsEmpty && result.Scalar != null &&
                Monad.MapExecution.ScalarRunner.RunChecked(result.Scalar, width).Equals(1),
                "Unused arguments blocked numeric lowering.");
        }

        string name = new('A', 200), param = new('b', 200);
        Good($"int {name}(int {param}){{return {param};}}", [name]);
        Bad($"int {name}X(){{return 1;}}", [name + "X"], "MS5204");
        Bad($"int F(int {param}X){{return 1;}}", ["F"], "MS5202", param + "X");

        var names = Enumerable.Range(0, 65).Select(i => $"Export{i}").ToImmutableArray();
        string source = string.Concat(names.Select(n => $"int {n}(){{return 1;}}"));
        Good(source, names[..64]);
        Bad(source, names, "MS5203");

        static string Steps(int count) => "text F(text x){" +
            string.Concat(Enumerable.Range(0, count).Select(i => $"var v{i}=Trim(x);")) + "return x;}";
        Require(Good(Steps(255), ["F"])[0].Graph.Nodes.Length == 256, "Parameter counted twice.");
        Bad(Steps(256), ["F"], "MS5111", "F");
        Bad("serial " + Steps(255), ["F"], "MS5111", "F");

        // Seed contributes one constant and one return binding. Root contributes
        // two locals and a return. Each call to Id adds three bindings but no node.
        static string Forwarders(int count) =>
            "int Root(){var seed=Seed();var alias=seed;" +
            string.Concat(Enumerable.Range(0, count).Select(i => $"var x{i}=Id(alias);")) +
            "return x0;}int Seed(){return 7;}int Id(int n){return n;}";
        var forwarded = Good(Forwarders(340), ["Root"])[0].Graph;
        Require(forwarded.Result == 1 && forwarded.Nodes is [{ Op: "Const", Literal: 7 }],
            "The 1,024-binding boundary changed or an alias created a slot.");
        Bad(Forwarders(341), ["Root"], "MS5112");
        Bad("int Root(){var x=Missing();return x;}int Missing(){return unknown;}",
            ["Root"], "MS5105", "unknown");
        Bad("int Root(){var x=Root();return x;}", ["Root"], "MS5110", "Root");
    }

    private static void ProgramCompatibility()
    {
        foreach (string source in new[]
        {
            "text main(text x){var n=Length(",
            "text main(text x){var a=Trim(missing);var b=Length(x);return b;}",
            "text main(text x){var a=Bad();return x;}int Bad(){return unknown;}",
            "text main(text x){var a=main(x);return x;}"
        })
        {
            var invalid = SyntaxTree.ParseText(source);
            var data = DataCompiler.Analyze(invalid);
            var library = DataCompiler.AnalyzeLibrary(invalid, ["main"]);
            Require(data.Graph == null && library.Functions.IsEmpty && !data.Diagnostics.IsEmpty &&
                data.Diagnostics.SequenceEqual(library.Diagnostics), "Shared source diagnostics diverged.");
        }

        var tree = SyntaxTree.ParseText("text main(text source){var r=ReadText(input.rate);return r;}");
        Require(DataCompiler.AnalyzeLibrary(tree, ["main"]).Functions.IsEmpty, "Library exposed host input.");
        var program = DataCompiler.Analyze(tree);
        Require(program.Diagnostics.IsEmpty && program.Graph?.Nodes is [{ Op: "ReadText", Resource: "rate" }],
            "Library analysis changed the data program contract.");
        var identity = SyntaxTree.ParseText("text main(text source){return source;}");
        Require(DataCompiler.Analyze(identity).Graph is { Result: 0, Nodes.IsEmpty: true } &&
            DataCompiler.AnalyzeLibrary(identity, ["main"]).Functions.Single().Graph.Result == 1,
            "The two entry point conventions collided.");
    }

    private static void Callbacks()
    {
        ClrImport fetch = new("Fetch", TextKind.Int, TextKind.Text, ClrEffect.Read);
        ClrImport json = new("JsonRate", TextKind.Text, TextKind.Int, ClrEffect.Pure);
        ClrImport unused = new("Unused", TextKind.Text, TextKind.Text, ClrEffect.Read);
        const string source = """
            text Choose(int flag,text raw){if(flag){return Quote(raw);}else{return raw;}}
            serial text Quote(text arg){
                var key=JsonRate(arg);var response=Fetch(key);var n=JsonRate(response);
                var formatted=FormatInt(n);return formatted;
            }
            int Decode(text cancellationToken){var n=JsonRate(cancellationToken);return n;}
            int Dormant(int key){var ignored=Fetch(key);return key;}
            text Echo(text x){return x;}
            text Private(text x){var value=Unused(x);return value;}
            """;
        var functions = Good(source, ["Choose", "Decode", "Dormant", "Echo"], [fetch, unused, json]);
        var choose = functions[0];
        Require(choose.IsAsync && choose.ClrImports.SequenceEqual([fetch, json]),
            "Manifest order, repeated callback or helper import filtering failed.");
        var calls = choose.Graph.Nodes.Where(n => n.Op == "ClrCall").ToArray();
        Require(calls.Select(n => n.Resource).SequenceEqual(["JsonRate", "Fetch", "JsonRate"]) &&
            calls.Select(n => n.Kind).SequenceEqual([TextKind.Int, TextKind.Text, TextKind.Int]),
            "Incorrect callback order or result kinds.");
        for (int i = 0; i < calls.Length; i++)
        {
            var call = calls[i];
            var site = call.CallSites.Single();
            Require(call.Inputs.SequenceEqual([i + 2]) && call.Guards.SequenceEqual([1]) &&
                (i == 0 ? call.After.IsEmpty : call.After.SequenceEqual([i + 2])) &&
                source.Substring(site.Start, site.Length) == "Quote(raw)", "Lost callback provenance or permission.");
        }
        var fetchSpan = calls[1].Span;
        Require(source.Substring(fetchSpan.Start, fetchSpan.Length) == "Fetch(key)", "Wrong callback source span.");
        Require(!functions[1].IsAsync && functions[1].ClrImports.SequenceEqual([json]) &&
            functions[2].IsAsync && functions[2].ClrImports.SequenceEqual([fetch]) &&
            functions[3].ClrImports.IsEmpty && !functions[3].IsAsync, "Another export changed the callback ABI.");

        const string isolated = "text main(text x){var n=JsonRate(x);return x;}";
        Good(isolated, ["main"], [json]);
        Bad(isolated, ["main"], "MS5106", "JsonRate");
        Require(DataCompiler.Analyze(SyntaxTree.ParseText(isolated)).Graph == null &&
            DataCatalog.Find("JsonRate") == null, "Library callbacks escaped their compilation.");
    }

    private static void CallbackSignatures()
    {
        static string Type(TextKind kind) => kind.ToString().ToLowerInvariant();
        var kinds = LibraryTypes.Supported;
        TextKind?[] secondInputs = [null, .. kinds.Select(k => (TextKind?)k)];
        foreach (var effect in Enum.GetValues<ClrEffect>())
        foreach (var first in kinds)
        foreach (var second in secondInputs)
        foreach (var result in kinds)
        {
            // Reverse the two parameter slots to catch call-site ordering errors
            // even when both arguments have the same type.
            var import = new ClrImport("Convert", first, result, effect, second)
                { Resource = effect == ClrEffect.Ordered ? "session" : null };
            string parameters = second is { } right ? $"{Type(right)} b,{Type(first)} a" : $"{Type(first)} a";
            string arguments = second == null ? "a" : "a,b";
            string source = $"{Type(result)} F({parameters}){{var v=Convert({arguments});return v;}}";
            var function = Good(source, ["F"], [import]).Single();
            var call = function.Graph.Nodes[^1];
            int[] slots = second == null ? [1] : [2, 1];
            Require(function.ClrImports.SequenceEqual([import]) && function.IsAsync == (effect != ClrEffect.Pure) &&
                call is { Op: "ClrCall", Resource: "Convert" } && call.Inputs.SequenceEqual(slots) &&
                function.Graph.Result == call.Id && call.Kind == result, $"Incorrect binding for {import}.");
        }
    }

    private static void BinaryCallbacks()
    {
        ClrImport fetch = new("Fetch", TextKind.Bytes, TextKind.Lines, ClrEffect.Read, TextKind.Int);
        ClrImport combine = new("Combine", TextKind.Lines, TextKind.Lines, ClrEffect.Pure, TextKind.Lines);
        const string source = """
            lines Pick(int flag,bytes raw,lines fallback){
                if(flag){return Compose(fallback,raw);}else{return fallback;}
            }
            serial lines Compose(lines rows,bytes input){
                var n=Count(rows);var found=Fetch(input,n);var joined=Combine(found,rows);return joined;
            }
            lines Repeat(lines x){var alias=x;var result=Combine(alias,x);return result;}
            """;
        var exports = Good(source, ["Pick", "Repeat"], [combine, fetch]);
        var calls = exports[0].Graph.Nodes.Where(n => n.Op == "ClrCall").ToArray();
        Require(exports[0].IsAsync && exports[0].ClrImports.SequenceEqual([combine, fetch]) &&
            calls.Length == 2 && calls[0].Inputs.SequenceEqual([2, 4]) && calls[1].Inputs.SequenceEqual([5, 3]) &&
            calls.All(c => c.Guards.SequenceEqual([1]) && c.After.SequenceEqual([c.Id - 1]) &&
                c.CallSites.Length == 1), "Binary calls lost helper slots, guards or serial prerequisites.");
        Require(!exports[1].IsAsync && exports[1].ClrImports.SequenceEqual([combine]) &&
            exports[1].Graph.Nodes[^1].Inputs.SequenceEqual([1, 1]), "Repeated array operands were collapsed.");

        Bad("lines F(bytes a){var r=Fetch(a);return r;}", ["F"], "MS5107", "Fetch", [fetch]);
        Bad("lines F(bytes a,text b){var r=Fetch(a,b);return r;}", ["F"], "MS5108", "b", [fetch]);
        Bad("lines F(bytes a,int n){var r=Fetch(a,n,n);return r;}", ["F"], "MS5107", "Fetch", [fetch]);
        Bad("lines F(bytes a){var r=Fetch(a,missing);return r;}", ["F"], "MS5105", "missing", [fetch]);
        Bad("bytes F(bytes a,int n){var r=Fetch(a,n);return r;}", ["F"], "MS5109", "r", [fetch]);
        const string swapped = "/* 🌱 */ lines F(bytes raw,int n){var r=Fetch(n,raw);return r;}";
        var errors = Analyze(swapped, ["F"], [fetch]);
        int start = swapped.IndexOf("n,raw", StringComparison.Ordinal);
        Require(errors.Functions.IsEmpty && errors.Diagnostics.Length == 2 &&
            errors.Diagnostics.All(d => d.Code == "MS5108") &&
            errors.Diagnostics[0].Span == new TextSpan(start, 1) &&
            errors.Diagnostics[1].Span == new TextSpan(start + 2, 3), "Expected diagnostics at both swapped operands.");
    }

    private static void InvalidCallbacks()
    {
        ClrImport fetch = new("Fetch", TextKind.Int, TextKind.Text, ClrEffect.Read);
        const string valid = "int F(int x){return x;}";
        Bad(valid + "text Fetch(int x){return x;}", ["F"], "MS5103", "Fetch", [fetch]);
        Bad("int F(int Fetch){return Fetch;}", ["F"], "MS5104", "Fetch", [fetch]);
        Bad(valid + "int G(int x){var Fetch=x;return x;}", ["F"], "MS5104", "Fetch", [fetch]);
        Bad("int F(int x){serial Fetch{}return x;}", ["F"], "MS5104", "Fetch", [fetch]);
        Bad("int F(int x){var a=Fetch();return x;}", ["F"], "MS5107", "Fetch", [fetch]);
        Bad("int F(int x){var a=Fetch(x,x);return x;}", ["F"], "MS5107", "Fetch", [fetch]);
        Bad("text F(text raw){var a=Fetch(raw);return a;}", ["F"], "MS5108", "raw", [fetch]);
        Bad("text F(int x){var a=fetch(x);return a;}", ["F"], "MS5106", "fetch", [fetch]);
        Bad("text F(){var a=ReadText(input.rate);return a;}", ["F"], "MS5200", "ReadText", [fetch]);

        const string hidden = """
            int F(int x){var ignored=G(x);return x;}
            text G(int cancellationToken){var v=Fetch(cancellationToken);return v;}
            """;
        Require(Good(hidden, ["F"], [fetch]).Single().IsAsync, "A private helper changed the ABI.");
        Bad(hidden, ["F", "G"], "MS5207", "cancellationToken", [fetch]);
        Bad("int F(int cancellationToken){var unused=Fetch(cancellationToken);return cancellationToken;}",
            ["F"], "MS5207", "cancellationToken", [fetch]);
    }

    private static void CallbackLimits()
    {
        var imports = Enumerable.Range(0, 16).Select(i =>
            new ClrImport($"Map{i}", TextKind.Int, TextKind.Int, ClrEffect.Pure)).ToImmutableArray();
        string Calls(int count) => "int F(int n){" + string.Concat(Enumerable.Range(0, count)
            .Select(i => $"var x{i}=Map{i % 16}(n);")) + "return x0;}";
        var full = Good(Calls(255), ["F"], imports).Single();
        Require(full.Graph.Nodes.Length == 256 && full.ClrImports.SequenceEqual(imports),
            "Valid callback or expanded node boundary rejected.");
        Bad(Calls(256), ["F"], "MS5111", "F", imports);

        // Invalid contracts are caller errors, even before parsing diagnostics.
        var broken = SyntaxTree.ParseText("int F(");
        void Reject(ImmutableArray<ClrImport> list)
        {
            try { DataCompiler.AnalyzeLibrary(broken, ["F"], list); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid programmatic callback contract accepted.");
        }
        Reject(default);
        Reject([null!]);
        Reject([imports[0], imports[0]]);
        Reject(imports.Add(imports[0] with { Name = "Seventeenth" }));
        Reject([imports[0] with { Name = "cancellationToken" }]);
        Reject([imports[0] with { Name = "Length" }]);
        Reject([imports[0] with { Name = new string('X', 201) }]);
        Reject([imports[0] with { Input = (TextKind)42 }]);
        Reject([imports[0] with { SecondInput = (TextKind)42 }]);
        Reject([imports[0] with { Output = (TextKind)42 }]);
        Reject([imports[0] with { Effect = (ClrEffect)42 }]);
    }
}
