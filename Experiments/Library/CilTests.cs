// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.CompilerServices;
using Monad.Compiler;

namespace Monad.Library;

public static partial class CilTests
{
    public static void Test()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int Choose(int flag, text raw) {
                var parsed = ParseInt(raw);
                if (flag) { return parsed; } else { return flag; }
            }
            serial int Strict(int flag, text raw) {
                var parsed = ParseInt(raw);
                if (flag) { return parsed; } else { return flag; }
            }
            serial int Guarded(int flag, int divisor) {
                if (flag) { var q = flag / divisor; return q; }
                else { var m = flag % 3; return m; }
            }
            int Remainder(int a, int b) { var x = a % b; return x; }
            int Wrap(int x) { var y = x * 2; var z = y + 1; return z; }
            bytes Snapshot(bytes data) { return data; }
            lines Route(lines rows) { var items = Distinct(rows); return items; }
            text Greeting() { var n = 42; var x = FormatInt(n); return x; }
            """), ["Choose", "Strict", "Guarded", "Remainder", "Wrap", "Snapshot", "Route", "Greeting"]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));

        IntegerLowering();
        StraightLineIntegers();
        UnreachableSlots();
        ConditionalIntegers();
        ConsoleMethods();
        var functions = analysis.Functions.Add(Shared()).Add(GuardedPrerequisite());
        var image = Cil.Emit("CilTests", "Test.Exports", functions);
        Check(image.SequenceEqual(Cil.Emit("CilTests", "Test.Exports", functions)));
        var changed = functions.SetItem(functions.Length - 1, GuardedPrerequisite(2));
        var other = Cil.Emit("CilTests", "Test.Exports", changed);
        Check(!image.SequenceEqual(other));
        var assembly = Assembly.Load(image);
        Check(assembly.ManifestModule.ModuleVersionId != Assembly.Load(other).ManifestModule.ModuleVersionId);
        var api = assembly.GetType("Test.Exports", throwOnError: true)!;
        CheckBodies(api, functions);
        Check(api.IsPublic && api.IsAbstract && api.IsSealed);
        Check(assembly.GetExportedTypes().SequenceEqual([api]));
        Check(api.GetMethods(BindingFlags.Static | BindingFlags.Public).Length == functions.Length);
        Check(api.GetMethod("Choose")!.GetParameters().Select(p => p.Name).SequenceEqual(["flag", "raw"]));
        Check(assembly.GetReferencedAssemblies().All(a =>
            a.Name is "System.Runtime" or "System.Private.CoreLib" or "Monad.Runtime"));

        T Bind<T>(string name) where T : Delegate => api.GetMethod(name)!.CreateDelegate<T>();
        var choose = Bind<Func<int, string, int>>("Choose");
        var strict = Bind<Func<int, string, int>>("Strict");
        var guarded = Bind<Func<int, int, int>>("Guarded");
        var remainder = Bind<Func<int, int, int>>("Remainder");
        var wrap = Bind<Func<int, int>>("Wrap");
        var snapshot = Bind<Func<byte[], byte[]>>("Snapshot");
        var route = Bind<Func<string[], string[]>>("Route");
        var greeting = Bind<Func<string>>("Greeting");
        var shared = Bind<Func<int, int>>("Shared");
        var gate = Bind<Func<int, string, int>>("Gate");

        Check(choose(0, "unused") == 0 && choose(-1, "41") == 41);
        Reject(() => choose(1, "unused"));
        Reject(() => choose(0, null!));
        Reject(() => choose(0, "\ud800"));
        Reject(() => strict(0, "unused"));
        Check(strict(0, "7") == 0 && guarded(0, 0) == 0);
        Check(gate(-1, "unused") == -1 && gate(0, "7") == 0);
        Reject(() => gate(0, "unused"));
        Check(guarded(int.MinValue, -1) == int.MinValue && guarded(-7, 3) == -2);
        Check(remainder(int.MinValue, -1) == 0 && remainder(-7, 3) == -1);
        Reject(() => guarded(1, 0));
        Reject(() => remainder(1, 0));
        Check(wrap(int.MaxValue) == -1 && greeting() == "42");
        byte[] bytes = [0, 255];
        byte[] copy = snapshot(bytes);
        bytes[0] = 1;
        Check(copy.SequenceEqual(new byte[] { 0, 255 }));
        Check(route(["a", "b", "a"]).SequenceEqual(["a", "b"]));
        Reject(() => route([null!]));
        Parallel.For(0, 128, i => Check(shared(i) == unchecked(i << 20)));

        Reject(() => Cil.Emit("Invalid", "Test.Exports", []));
        Reject(() => Cil.Emit("Monad.Runtime", "Test.Exports", functions));
        Reject(() => Cil.Emit("Invalid", "Test..Exports", functions));
        Reject(() => Cil.Emit("Invalid", "Test.Exports", [functions[0], functions[0]]));
        Reject(() => Cil.Emit("Invalid", "Test.Exports", [functions[0] with { Graph = new([], 0) }]));
        Callbacks();
        ArrayCallbacks();
    }

    private static void Callbacks()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            text Quote(int flag, text raw) {
                var rate = JsonRate(raw);
                if (flag) {
                    var twice = rate + rate;
                    var label = Describe(twice);
                    return label;
                } else { return raw; }
            }
            serial int RequireLabel(int x) { var unused = Describe(x); return x; }
            int Pair(int x) {
                var first = Adjust(x);
                var second = Adjust(x);
                return first + second;
            }
            text Pipeline(text x) { var y = Clean(x); var z = Render(y); return z; }
            """), ["Quote", "RequireLabel", "Pair", "Pipeline"], [
                new("Describe", TextKind.Int, TextKind.Text, ClrEffect.Pure),
                new("JsonRate", TextKind.Text, TextKind.Int, ClrEffect.Pure),
                new("Adjust", TextKind.Int, TextKind.Int, ClrEffect.Pure),
                new("Render", TextKind.Text, TextKind.Text, ClrEffect.Pure),
                new("Clean", TextKind.Text, TextKind.Text, ClrEffect.Pure)
            ]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));
        var image = Cil.Emit("Callbacks", "Test.Hooks", analysis.Functions);
        Check(image.SequenceEqual(Cil.Emit("Callbacks", "Test.Hooks", analysis.Functions)));
        var api = Assembly.Load(image).GetType("Test.Hooks", throwOnError: true)!;
        CheckBodies(api, analysis.Functions);
        var method = api.GetMethod("Quote")!;
        Check(method.GetParameters().Select(p => p.Name).SequenceEqual(["flag", "raw", "Describe", "JsonRate"]));
        var quote = method.CreateDelegate<Func<int, string, Func<int, string>, Func<string, int>, string>>();
        var require = api.GetMethod("RequireLabel")!.CreateDelegate<Func<int, Func<int, string>, int>>();
        var pair = api.GetMethod("Pair")!.CreateDelegate<Func<int, Func<int, int>, int>>();
        var pipeline = api.GetMethod("Pipeline")!
            .CreateDelegate<Func<string, Func<string, string>, Func<string, string>, string>>();

        int calls = 0;
        int Rate(string _) { calls++; return 21; }
        Check(quote(0, "raw", _ => throw new Exception(), Rate) == "raw" && calls == 0);
        Check(quote(1, "raw", n => $"{n} units", Rate) == "42 units" && calls == 1);
        // Same delegate type and opposite manifest/call order. Bind by import name.
        Check(pipeline("x", s => $"[{s}]", s => s + "!") == "[x!]");
        calls = 0;
        Check(pair(3, n => { calls++; return n; }) == 6 && calls == 2);
        Parallel.For(0, 128, i => Check(pair(0, _ => i) == i + i));

        Reject(() => require(1, _ => null!));
        Reject(() => require(1, _ => "\ud800"));
        Reject(() => require(1, _ => new string('x', TextCatalog.MaxUnits + 1)));
        Reject(() => pipeline("x", _ => throw new Exception("Invalid input reached Render."), _ => null!));
        try { quote(0, "raw", _ => "unused", null!); throw new Exception("Accepted a missing callback."); }
        catch (ArgumentNullException e) when (e.ParamName == "JsonRate") { }
        var fault = new FormatException("bad rate");
        try { quote(1, "raw", _ => "unused", _ => throw fault); throw new Exception("Lost callback failure."); }
        catch (FormatException e) when (ReferenceEquals(e, fault)) { }
    }

    private static void ArrayCallbacks()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            bytes Packet(int enabled, bytes data) {
                if (enabled) {
                    var pair = Mix(data, data);
                    var result = ConcatBytes(pair, data);
                    return result;
                } else { return data; }
            }
            serial lines Freeze(lines rows) {
                var first = MergeRows(rows, rows);
                var ignored = Touch(rows);
                var result = AppendLines(first, rows);
                return result;
            }
            lines Label(int code, bytes data) { var rows = Describe(code, data); return rows; }
            """), ["Packet", "Freeze", "Label"], [
                new("Mix", TextKind.Bytes, TextKind.Bytes, ClrEffect.Pure, TextKind.Bytes),
                new("MergeRows", TextKind.Lines, TextKind.Lines, ClrEffect.Pure, TextKind.Lines),
                new("Touch", TextKind.Lines, TextKind.Bytes, ClrEffect.Pure),
                new("Describe", TextKind.Int, TextKind.Lines, ClrEffect.Pure, TextKind.Bytes)
            ]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));
        var image = Cil.Emit("ArrayCallbacks", "Test.Arrays", analysis.Functions);
        var api = Assembly.Load(image).GetType("Test.Arrays", throwOnError: true)!;
        var packet = api.GetMethod("Packet")!
            .CreateDelegate<Func<int, byte[], Func<byte[], byte[], byte[]>, byte[]>>();
        var freeze = api.GetMethod("Freeze")!
            .CreateDelegate<Func<string[], Func<string[], string[], string[]>, Func<string[], byte[]>, string[]>>();
        var label = api.GetMethod("Label")!
            .CreateDelegate<Func<int, byte[], Func<int, byte[], string[]>, string[]>>();

        byte[] data = [3];
        Check(packet(0, data, (_, _) => throw new Exception("Unchosen callback ran."))[0] == 3);
        var output = packet(1, data, (left, right) =>
        {
            left[0] = 7;
            Check(right[0] == 3);
            right[0] = 8;
            return left;
        });
        Check(output is [7, 3] && data is [3]);
        Check(packet(1, [], (left, right) =>
        {
            Check(!ReferenceEquals(left, right));
            return left;
        }).Length == 0);
        Check(label(5, data, (code, bytes) => [$"{code}/{bytes[0]}"]) is ["5/3"]);

        // Mutate the first callback's return buffer from the next serial step.
        // The cached result and original rows must both stay intact.
        string[] rows = ["original"];
        string[] held = ["saved"];
        var result = freeze(rows, (left, right) =>
        {
            left[0] = "left";
            Check(right[0] == "original");
            right[0] = "right";
            return held;
        }, input =>
        {
            held[0] = "late";
            input[0] = "changed";
            return [];
        });
        Check(result is ["saved", "original"] && rows is ["original"]);
        Reject(() => label(5, data, (_, _) => [null!]));
        Reject(() => label(5, data, (_, _) => ["\ud800"]));
        Reject(() => freeze(rows, (a, _) => a, _ => null!));
        Reject(() => freeze(rows, (a, _) => a, _ => new byte[TextCatalog.MaxUnits + 1]));
    }

    // A skipped predecessor settles without evaluating its own unguarded After chain.
    private static LibraryFunction GuardedPrerequisite(int literal = 1) => new("Gate", ["flag", "raw"],
        [TextKind.Int, TextKind.Text], TextKind.Int, new([
            new(1, "Parameter", TextKind.Int, [], default) { Literal = 0 },
            new(2, "Parameter", TextKind.Text, [], default) { Literal = 1 },
            new(3, "ParseInt", TextKind.Int, [2], default),
            new(4, "Const", TextKind.Int, [], default) { Literal = literal, Guards = [-1], After = [3] },
            new(5, "Copy", TextKind.Int, [1], default) { After = [4] }
        ], 5));

    // Compare the inspection decision with the actual persisted method.
    internal static void CheckBodies(Type api, IEnumerable<LibraryFunction> functions)
    {
        foreach (var function in functions)
        {
            var decision = Cil.ChooseBody(LibraryPlanning.Create(function));
            var method = api.GetMethod(function.Name)!;
            Check(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining) == decision.InlineHint);
            bool Nested(string suffix) => api.GetNestedType($"<{function.Name}>{suffix}", BindingFlags.NonPublic) != null;
            Check(Nested("Frame") == (decision.Strategy == Cil.Body.GetterFrame));
            if (decision.Strategy == Cil.Body.GetterFrame)
            {
                var frame = api.GetNestedType($"<{function.Name}>Frame", BindingFlags.NonPublic)!;
                var slots = LibraryPlanning.Create(function).ReachableSlots();
                foreach (var node in function.Graph.Nodes)
                    Check((frame.GetMethod($"Get{node.Id}", BindingFlags.Instance | BindingFlags.NonPublic) != null)
                        == slots.Contains(node.Id));
            }
            Check(Nested("Plan") == (decision.Strategy == Cil.Body.AsyncFrame));
            Check(Nested("Sequence") == (decision.Strategy == Cil.Body.AsyncSequence));
            if (decision.Strategy == Cil.Body.AsyncIndependent)
            {
                var description = Cil.DescribeBody(LibraryPlanning.Create(function)).Async!;
                Check(description.CallbackSites == 2 && description.ObjectArrayLength == 0 &&
                    description.SlotArrayLength == 0 && description.LazyCellLimit == 0);
            }
            if (decision.Strategy is Cil.Body.AsyncFrame or Cil.Body.AsyncSequence)
            {
                var description = Cil.DescribeBody(LibraryPlanning.Create(function)).Async!;
                if (decision.Strategy == Cil.Body.AsyncSequence)
                {
                    var sequence = api.GetNestedType($"<{function.Name}>Sequence", BindingFlags.NonPublic)!;
                    Check(sequence.IsValueType && typeof(Monad.Runtime.IAsyncSequence).IsAssignableFrom(sequence));
                    var fields = sequence.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                    Check(fields.All(f => f.FieldType == typeof(int) || f.FieldType.IsSubclassOf(typeof(Delegate))));
                    Check(fields.Count(f => f.Name.StartsWith("Provider", StringComparison.Ordinal)) == description.ProviderFields);
                    Check(fields.Where(f => f.Name.StartsWith("Value", StringComparison.Ordinal))
                        .Select(f => int.Parse(f.Name[5..])).Order().SequenceEqual(description.SavedSlots));
                    Check(description.ObjectArrayLength == 0 && description.SlotArrayLength == 0 &&
                        description.LazyCellLimit == 0 && description.ResumeSites == description.CallbackSites);
                }
                else Check(description.ObjectArrayLength == method.GetParameters().Length - 1 &&
                    description.SlotArrayLength == function.Graph.Nodes.Length + 1 && description.ResumeSites == 0);
            }
            Check(Nested("Regions") == (decision.Strategy == Cil.Body.IntegerRegions));
            if (decision.Strategy == Cil.Body.IntegerRegions)
            {
                var frame = api.GetNestedType($"<{function.Name}>Regions", BindingFlags.NonPublic)!;
                var getters = frame.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(m => m.Name.StartsWith("Get", StringComparison.Ordinal)).Select(m => int.Parse(m.Name[3..]));
                Check(getters.Order().SequenceEqual(decision.SharedSlots));
            }
        }
    }

    private static bool CompactInteger(LibraryFunction function) =>
        Cil.ChooseBody(LibraryPlanning.Create(function)).InlineHint;

    private static void IntegerLowering()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int Pick(int flag, int a, int b) {
                if (flag) { return a; } else { return b; }
            }
            int Diamond(int x, int y) {
                var square = x * x;
                var a = Pick(y, square, x);
                var b = a - square;
                if (x < y) { return b; } else { return square; }
            }
            int Nonzero(int x) { if (x) { return 1; } else { return 0; } }
            int Zero(int x) { if (x) { return 0; } else { return 1; } }
            int Constant() { return 42; }
            int Identity(int x) { return x; }
            int Partial(int x, int y) { var z = x / y; return z; }
            serial int Ordered(int x) { var y = x + 1; var z = y + x; return z; }
            """), ["Diamond", "Constant", "Identity", "Partial", "Ordered", "Nonzero", "Zero"]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));

        var functions = analysis.Functions;
        var api = Assembly.Load(Cil.Emit("Tiny", "Tiny.Math", functions)).GetType("Tiny.Math")!;
        foreach (var function in functions)
        {
            bool expected = function.Name is "Diamond" or "Constant" or "Identity" or "Nonzero" or "Zero";
            Check(CompactInteger(function) == expected);
            Check(api.GetMethod(function.Name)!.MethodImplementationFlags
                .HasFlag(MethodImplAttributes.AggressiveInlining) == expected);
        }
        Check(api.GetMethod("Constant")!.CreateDelegate<Func<int>>()() == 42);
        Check(api.GetMethod("Identity")!.CreateDelegate<Func<int, int>>()(int.MinValue) == int.MinValue);
        var method = api.GetMethod("Diamond")!;
        Check(method.GetParameters().Select(p => p.Name).SequenceEqual(["x", "y"]));
        var diamond = method.CreateDelegate<Func<int, int, int>>();
        int[] values = [int.MinValue, -65537, -3, -1, 0, 1, 3, 65537, int.MaxValue];
        var zero = api.GetMethod("Zero")!.CreateDelegate<Func<int, int>>();
        var nonzero = api.GetMethod("Nonzero")!.CreateDelegate<Func<int, int>>();
        foreach (int x in values)
            Check(zero(x) == (x == 0 ? 1 : 0) && nonzero(x) == (x != 0 ? 1 : 0));
        foreach (int x in values)
        foreach (int y in values)
        {
            int square = unchecked(x * x);
            Check(diamond(x, y) == (x < y ? unchecked((y != 0 ? square : x) - square) : square));
        }

        var shared = Shared();
        Check(!CompactInteger(shared));
        // Seven nodes suffice to exceed the limit on the expanded tree.
        Check(!CompactInteger(shared with { Graph = new(shared.Graph.Nodes[..7], 7) }));
    }

    private static void UnreachableSlots()
    {
        var analysis = DataCompiler.AnalyzeLibrary(SyntaxTree.ParseText("""
            int Plain(int x, int k) { var a = x + k; return a * k; }
            int Unused(int x, int k) { var a = x + k; var u = a / k; return a * k; }
            int Annotated(int x, lines rows, text raw) {
                var a = ParseInt(raw);
                var b = Probe(a);
                return x;
            }
            int Mixed(int x, int k, text raw) {
                var a = ParseInt(raw);
                var b = Probe(a);
                return x / k;
            }
            int Conditional(int x, int k) {
                var d = x / k;
                if (x) { return d; } else { return k; }
            }
            serial int Forced(int x, int k) { var d = x / k; return x; }
            """), ["Plain", "Unused", "Annotated", "Mixed", "Conditional", "Forced"],
            [new("Probe", TextKind.Int, TextKind.Int, ClrEffect.Pure)]);
        if (!analysis.Diagnostics.IsEmpty)
            throw new Exception(string.Join(Environment.NewLine, analysis.Diagnostics));
        var functions = analysis.Functions;
        var api = Assembly.Load(Cil.Emit("Closure", "Test.Closure", functions)).GetType("Test.Closure")!;
        CheckBodies(api, functions);
        byte[] Code(string name) => api.GetMethod(name)!.GetMethodBody()!.GetILAsByteArray()!;
        // No extra spill for a value whose second user is unreachable.
        Check(Code("Plain").SequenceEqual(Code("Unused")));
        foreach (var f in functions)
            Check(CompactInteger(f) == (f.Name is "Plain" or "Unused" or "Annotated"));
        var unused = api.GetMethod("Unused")!.CreateDelegate<Func<int, int, int>>();
        var marked = api.GetMethod("Annotated")!.CreateDelegate<Func<int, string[], string, Func<int, int>, int>>();
        var mixed = api.GetMethod("Mixed")!.CreateDelegate<Func<int, int, string, Func<int, int>, int>>();
        var conditional = api.GetMethod("Conditional")!.CreateDelegate<Func<int, int, int>>();
        var forced = api.GetMethod("Forced")!.CreateDelegate<Func<int, int, int>>();
        int Never(int _) => throw new Exception("An unreachable callback ran.");
        Check(unused(int.MaxValue, 0) == 0 && unused(int.MaxValue, 1) == int.MinValue);
        Check(marked(4, ["ok"], "unparseable", Never) == 4 && mixed(8, 2, "bad", Never) == 4);
        Reject(() => marked(1, [null!], "1", Never));
        Reject(() => marked(1, [], "\ud800", Never));
        Reject(() => mixed(1, 1, null!, Never));
        try { marked(1, [], "0", null!); throw new Exception("Missing capability accepted."); }
        catch (ArgumentNullException e) when (e.ParamName == "Probe") { }
        try { mixed(1, 0, "1", null!); throw new Exception("Missing capability accepted."); }
        catch (ArgumentNullException e) when (e.ParamName == "Probe") { }
        Check(conditional(0, 0) == 0 && conditional(int.MinValue, -1) == int.MinValue);
        Reject(() => conditional(1, 0));
        Reject(() => forced(1, 0));
        // The verifier still sees every edge, even for unused partial arithmetic.
        var source = functions.Single(f => f.Name == "Unused");
        var bad = source.Graph.Nodes.Single(n => n.Op == "Div");
        Reject(() => Cil.Emit("Bad", "Test.Bad", [source with
        {
            Graph = new(source.Graph.Nodes.SetItem(bad.Id - 1, bad with { Inputs = [1, bad.Id] }), source.Graph.Result)
        }]));
    }

    private static void StraightLineIntegers()
    {
        // A copy with two users can hide an exponential expansion. Demand
        // each such producer once, including IDs beyond the old 32-bit mask.
        var nodes = new List<DataNode>
        {
            new(1, "Parameter", TextKind.Int, [], default) { Literal = 0 },
            new(2, "Parameter", TextKind.Int, [], default) { Literal = 1 }
        };
        int Append(string operation, params int[] inputs)
        {
            nodes.Add(new(nodes.Count + 1, operation, TextKind.Int, [.. inputs], default));
            return nodes.Count;
        }
        LibraryFunction Make(string name, int result) => new(name, ["x", "y"], [TextKind.Int, TextKind.Int],
            TextKind.Int, new([.. nodes], result));
        int value = 1;
        for (int i = 0; i < 12; i++)
        {
            int copy = Append("Copy", value);
            value = Append("Add", Append("Mul", copy, copy), 2);
        }
        var poly = Make("Poly", value);
        var dead = Make("Unused", 1);
        // Unreachable division cannot affect the result or the selected lowering.
        var wideChoice = Make("Choice", Append("Select", 2, value, 1));
        nodes.RemoveAt(nodes.Count - 1);
        Append("Div", value, 2);
        var partial = Make("Partial", 1);
        nodes.RemoveRange(2, nodes.Count - 2);

        // The 33rd slot alone used to force a getter frame. Both chains
        // have expanded cost below 64, isolating the slot limit.
        int link = 1;
        while (nodes.Count < 32) link = Append(nodes.Count % 2 == 0 ? "Add" : "Mul", link, 2);
        var chain32 = Make("Chain32", link);
        var chain33 = Make("Chain33", Append("Add", link, 2));
        Check(CompactInteger(chain32) && !CompactInteger(chain33));
        nodes.RemoveRange(2, nodes.Count - 2);

        // Slots 3 and 35 must not alias. Each is shared, and slot 35 is
        // first demanded only after slot 3 is already live in a local.
        int first = Append("Mul", 1, 2);
        while (nodes.Count < 34) Append("Copy", 2);
        int second = Append("Less", 1, 2);
        int delta = Append("Sub", first, second);
        var separated = Make("Separated", Append("Add", delta, Append("Mul", first, second)));
        nodes.RemoveRange(2, nodes.Count - 2);

        // A copy first read in one arm cannot supply the other path at
        // the join unless both arms stored it.
        int common = Append("Copy", Append("Sub", 1, 2));
        int pick = Append("Select", 2, common, 1);
        var join = Make("Join", Append("Add", pick, common));
        nodes.RemoveRange(2, nodes.Count - 2);
        int chain = 1;
        while (nodes.Count < 256) chain = Append("Sub", 2, chain);
        var deep = Make("Deep", chain);
        var api = Assembly.Load(Cil.Emit("Linear", "Linear.Math",
            [poly, dead, wideChoice, partial, deep, separated, join, chain32, chain33, Shared()]))
            .GetType("Linear.Math")!;
        foreach (string name in new[] { "Chain32", "Unused", "Separated", "Partial" })
        {
            Check(api.GetMethod(name)!.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining));
            Check(api.GetNestedType($"<{name}>Frame", BindingFlags.NonPublic) == null);
        }
        foreach (string name in new[] { "Poly", "Shared", "Deep", "Chain33" })
        {
            var method = api.GetMethod(name)!;
            Check(!method.MethodImplementationFlags.HasFlag(MethodImplAttributes.AggressiveInlining));
            Check(api.GetNestedType($"<{name}>Frame", BindingFlags.NonPublic) == null);
        }
        Check(api.GetNestedType("<Choice>Frame", BindingFlags.NonPublic) == null);
        Check(api.GetMethod("Choice")!.GetMethodBody()!.GetILAsByteArray()!.Length < 512);
        Check(api.GetMethod("Poly")!.GetMethodBody()!.GetILAsByteArray()!.Length < 512);
        Check(api.GetMethod("Unused")!.GetMethodBody()!.GetILAsByteArray()!.Length < 8);
        Func<int, int, int> Bind(string key) => api.GetMethod(key)!.CreateDelegate<Func<int, int, int>>();
        var polynomial = Bind("Poly");
        var dormant = Bind("Partial");
        var choice = Bind("Choice");
        var subtract = Bind("Deep");
        var atLimit = Bind("Chain32");
        var beyond = Bind("Chain33");
        var split = Bind("Separated");
        var joined = Bind("Join");
        var random = new Random(806);
        for (int i = 0; i < 1024; i++)
        {
            int x = (int)random.NextInt64(int.MinValue, int.MaxValue + 1L);
            int y = i % 4 == 0 ? 0 : (int)random.NextInt64(int.MinValue, int.MaxValue + 1L);
            int expected = x;
            for (int j = 0; j < 12; j++) expected = unchecked(expected * expected + y);
            Check(polynomial(x, y) == expected);
            Check(choice(x, y) == (y == 0 ? x : expected));
            Check(dormant(x, y) == x);
            Check(subtract(x, y) == x); // 254 alternating subtractions
            int result = x;
            for (int j = 0; j < 15; j++) result = unchecked((result + y) * y);
            Check(atLimit(x, y) == result && beyond(x, y) == unchecked(result + y));
            int less = x < y ? 1 : 0;
            Check(split(x, y) == unchecked(x * y - less + x * y * less));
            Check(joined(x, y) == unchecked((y == 0 ? x : x - y) + (x - y)));
        }
    }

    private static LibraryFunction Shared()
    {
        // Twenty diamonds, then a chain to the node limit. Repeated edges must
        // reuse the current call's values and never see another invocation's inputs.
        var nodes = new List<DataNode> { new(1, "Parameter", TextKind.Int, [], default) { Literal = 0 } };
        for (int i = 1; i < 256; i++)
            nodes.Add(i <= 20 ? new(i + 1, "Add", TextKind.Int, [i, i], default)
                              : new(i + 1, "Copy", TextKind.Int, [i], default));
        return new("Shared", ["x"], [TextKind.Int], TextKind.Int, new([.. nodes], nodes.Count));
    }

    private static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new Exception($"Unexpected generated library result for {expression}.");
    }

    private static void Reject(Action run)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected invalid library data to be rejected.");
    }
}
