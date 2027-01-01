// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json.Nodes;
using Monad.Computation;
using Monad.MapExecution;

// Construct the lowered forms directly. The wire represents generic uses
// at closed ports and bounded tail transfers with counted steps.
internal static class CompilerScaleChecks
{
    private const string Option = "record.Option.hasValue.int.value.int@unit.Maybe";
    private const string Payload = "record.Payload.choice.(Option.hasValue.int.value.int:Maybe).image.bytes@unit.Output";

    private static Activity Arg(int id, string type = "int") =>
        new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
    private static Activity Int(int id, int value) =>
        new(id, Form.Constant, "Const", "int", [], [], [], Literal: value);
    private static Activity Op(int id, string name, string type, params int[] inputs) =>
        new(id, Form.Apply, name, type, [.. inputs], [], []);
    private static Activity Select(int id, string type, int test, int yes, int no) =>
        new(id, Form.Select, "Select", type, [test, yes, no], [], []);
    private static NamedPlan Body(string name, params Activity[] steps) =>
        new(name, Plan.Create([.. steps], steps.Length));

    private static NamedPlan[] Build(int count, int depth, bool fault = false)
    {
        // Each layer has a dormant, faulting sibling. Loading the nested
        // value through a different unit must preserve the inner owner.
        var layers = new List<string> { Payload };
        for (int i = 2; i < depth; i++)
            layers.Add($"record.Layer{i}.unused.int.item." +
                RecordLayout.NestedField(layers[^1], "@unit.Transport") + "@unit.Transport");

        // A bounded tail transfer from zero to Length(text) carries an
        // accumulator. It must pay exactly one visit per UTF-16 code unit.
        var make = new List<Activity> {
            Arg(1, "text"), Op(2, "Length", "int", 1), Int(3, 0),
            Op(4, "IterateRange.Count.Next", "int", 3, 3, 2),
            Op(5, "call.Closed.Int", "int", 4),
            Op(6, "call.Pass.Int0", "int", 5), Op(7, "call.Maybe.Build", Option, 6),
            Op(8, "Utf8", "bytes", 1), Op(9, "call.Closed.Bytes", "bytes", 8),
            Op(10, "Record", Payload, 7, 9), Op(11, "call.Closed.Payload", Payload, 10),
            Op(12, "Div", "int", 3, 3)
        };
        int value = 11;
        foreach (var layer in layers.Skip(1))
        {
            make.Add(Op(make.Count + 1, "Record", layer, 12, value));
            value = make.Count;
        }
        var read = new List<Activity> { Arg(1, layers[^1]) };
        for (int i = layers.Count - 2; i >= 0; --i)
            read.Add(Op(read.Count + 1, "Field.1", layers[i], read.Count));

        // One identity operation specialized at three distinct ports. A
        // lookalike record or another closed type is not interchangeable.
        static NamedPlan Identity(string name, string type) =>
            Body(name, Arg(1, type), Op(2, "Copy", type, 1));
        var bodies = new List<NamedPlan> {
            Body("Browser.main", Arg(1, "text"), Op(2, "call.Transport.Make", layers[^1], 1),
                Op(3, "call.Transport.Read", Payload, 2), Op(4, "Field.0", Option, 3),
                Op(5, "Field.0", "int", 4), Op(6, "Field.2", "bytes", 3),
                new Activity(7, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new([]) },
                Select(8, "bytes", 5, 6, 7)),
            Body("Playground.ErrorOffset", Arg(1, "text"), Op(2, "call.Transport.Make", layers[^1], 1),
                Op(3, "call.Transport.Read", Payload, 2), Op(4, "Field.0", Option, 3),
                Op(5, "Field.1", "int", 4), Int(6, 0), Op(7, "Sub", "int", 6, 5)),
            new("Transport.Make", Plan.Create([.. make], value)),
            Body("Transport.Read", [.. read]),
            Body("Count.Next", Arg(1), Arg(2), Arg(3), Op(4, "Same", "bool", 2, 3),
                Int(5, 1), Op(6, "Add", "int", 1, 5), Op(7, "IterationResult", "iteration.int", 4, 6)),
            Body("Maybe.Build", Arg(1), Int(2, 0), Int(3, 1), Select(4, "int", 1, 3, 2),
                Op(5, "Div", "int", 1, fault ? 2 : 1) with { Guards = [4] },
                Select(6, "int", 4, 5, 2), Op(7, "Record", Option, 4, 6)),
            Identity("Closed.Int", "int"), Identity("Closed.Bytes", "bytes"), Identity("Closed.Payload", Payload)
        };

        // Grow the reachable call graph without unused padding. Each
        // internal helper passes its left child's result to its right.
        static string Name(int i) => $"Pass.Int{i}";
        int helpers = count - bodies.Count;
        for (int i = 0; i < helpers; i++)
        {
            int left = 2 * i + 1;
            var steps = new List<Activity> { Arg(1) };
            for (int j = left; j < helpers && j <= left + 1; ++j)
                steps.Add(Op(steps.Count + 1, "call." + Name(j), "int", steps.Count));
            // The tightest length check is in the last helper. A large
            // graph must still enforce it, even after proof limits run out.
            if (steps.Count == 1) steps.Add(Op(2, "Copy", "int", 1));
            for (int k = 0; k < 10; k++)
            {
                int previous = steps.Count;
                steps.Add(Int(previous + 1, 4097 + (helpers - i - 1) * 10 + k));
                steps.Add(Op(previous + 2, "Less", "int", previous, previous + 1));
                steps.Add(Op(previous + 3, "Require", "int", previous + 2, previous));
            }
            bodies.Add(Body(Name(i), [.. steps]));
        }
        return [.. bodies];
    }

    private static void Reject(byte[] wire, string message)
    {
        try { CompilerModelChecks.Verify(wire); }
        catch (InvalidDataException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected model refusal for {message}.");
    }

    internal static void Run()
    {
        var large = Build(1025, RecordLayout.MaxDepth);
        var bytes = CompilerModelChecks.Wire(large);
        var model = CompilerModelChecks.Verify(bytes);
        if (model.Definitions.Sum(d => d.Plan.Steps.Length) <= 32000)
            throw new Exception("Expected a large compiler workload.");
        var entry = model.Analyze("Browser.main");
        if (entry.Dependencies.Length != large.Length - 2 || !model.UsesForeignFields ||
            RecordLayout.Ports(entry.Dependencies.Single(d => d.Name == "Transport.Make").Output)
                .First().Layout.Depth != RecordLayout.MaxDepth)
            throw new Exception("Lost reachable bodies, nested records or field ownership.");
        var emit = CompilerModelChecks.Runner(model, "Browser.main");
        var locate = CompilerModelChecks.Runner(model, "Playground.ErrorOffset");
        var failing = CompilerModelChecks.Verify(CompilerModelChecks.Wire(Build(12, 3, fault: true)));
        var tag = CompilerModelChecks.Runner(failing, "Browser.main");
        var payload = CompilerModelChecks.Runner(failing, "Playground.ErrorOffset");
        foreach (bool prepared in new[] { false, true })
        {
            object Invoke(EntryRunner runner, string text, IterationOptions? options = null) =>
                prepared ? runner.Run([text], default, options) : runner.RunChecked([text], default, options);

            foreach (string text in new[] { "", "a\0\U0001F4E6", new string('x', 4096) })
            {
                int visits = 0;
                var image = (byte[])Invoke(emit, text, new(text.Length, e =>
                {
                    if (e.Phase == IterationPhase.Visit) visits++;
                }));
                if (visits != text.Length || !image.SequenceEqual(Encoding.UTF8.GetBytes(text)) ||
                    (int)Invoke(locate, text) != (text.Length == 0 ? 0 : -1))
                    throw new Exception("Changed tail visits, selected image or optional value.");
                if (image.Length > 0) image[0] ^= 1;
            }
            try { Invoke(emit, new string('x', 4097)); throw new Exception("Lost a private length check."); }
            catch (ContractException) { }
            try { Invoke(emit, "abcd", new(3)); throw new Exception("Ignored the tail transfer budget."); }
            catch (IterationLimitException error) when (error.Limit == 3) { }
            if (!((byte[])Invoke(emit, "abcd", new(4))).AsSpan().SequenceEqual("abcd"u8))
                throw new Exception("Exhausted budget leaked into the next invocation.");

            if ((int)Invoke(payload, "") != 0 || (byte[])Invoke(tag, "x") is not [120])
                throw new Exception("Forced a missing or unobserved optional payload.");
            try { Invoke(payload, "x"); throw new Exception("Skipped the selected payload fault."); }
            catch (DivideByZeroException) { }
            if ((int)Invoke(payload, "") != 0) throw new Exception("Payload failure leaked across calls.");
        }

        Reject(new byte[(16 << 20) + 1], "Malformed entry package");
        Reject(CompilerModelChecks.Wire(Build(12, RecordLayout.MaxDepth + 1)), "Record nesting exceeds");
        var small = CompilerModelChecks.Wire(Build(13, 3));
        void Mutate(string body, int id, Action<JsonNode> change, string expected)
        {
            var document = JsonNode.Parse(small)!;
            var export = document["bodies"]!.AsArray().Select(b => b!["exports"]![0]!)
                .Single(e => e["name"]!.GetValue<string>() == body);
            change(export["plan"]!["steps"]![id - 1]!["activity"]!);
            Reject(Encoding.UTF8.GetBytes(document.ToJsonString()), expected);
        }

        Mutate("Closed.Int", 2, a => a["name"] = "call.Closed.Int", "Cycle at");
        Mutate("Pass.Int3", 2, a => a["name"] = "call.Pass.Int0", "Cycle at");
        Mutate("Transport.Make", 4, a => a["inputs"] = new JsonArray(3, 3), "IterateRange.Count.Next");
        Mutate("Transport.Make", 9, a => a["name"] = "call.Closed.Int", "call.Closed.Int");
        Mutate("Browser.main", 4, a => a["type"] = Option.Replace("Maybe", "Other"), "Field.0");
        Mutate("Browser.main", 6, a => a["name"] = "Field.1", "Field.1");
        Mutate("Maybe.Build", 6, a => a["inputs"] = new JsonArray(4, 2, 5), "Invalid Select");
        Console.WriteLine($"PASS {large.Length} compiler definitions, {large.Sum(d => d.Plan.Steps.Length)} activities, " +
            $"{bytes.Length} bytes, {RecordLayout.MaxDepth} record levels, " +
            "bounded tail transfers, closed calls and optional demand");
    }
}
