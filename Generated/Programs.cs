// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static partial class GeneratedChecks
{
    // Change the version when the mapping (seed, zero-based index) -> source changes.
    private const string Version = "v1";

    private static Source Generate(int seed, int index)
    {
        // A local 32-bit LCG keeps the stream independent of runtime Random changes.
        uint state = unchecked((uint)seed + (uint)index * 0x9e3779b9u);
        int Next(int count)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return (int)(((ulong)state * (uint)count) >> 32);
        }
        string Pick(string a, string b) => Next(2) == 0 ? a : b;
        string Cell() => Pick("db", "log");
        Step Effect(string id, string arg) => Next(4) switch
        {
            0 => new(id, "read", Resource: Cell()),
            1 => new(id, "opaque", [arg]),
            _ => new(id, "write", [arg], Resource: Cell())
        };

        int[] literals = [0, 1, -1, int.MaxValue, int.MinValue];
        Step x = new("x", "const", Value: literals[Next(literals.Length)]);
        Step y = Next(6) switch
        {
            0 => new("y", "fail"),
            1 => new("y", "check", ["x"]),
            2 => new("y", "add", ["x", "x"]),
            3 => new("y", "read", Resource: Cell()),
            _ => Effect("y", "x")
        };
        // Budget two producers, one forwarded copy, one sink and two spare nodes.
        // A second forwarded port uses one of the two spare slots.
        bool pair = Next(2) == 0;
        string input = Pick("x", "y");
        string other = input == "x" ? "y" : "x";
        Step call = new("c", "call", [input, other], Function: "relay");
        Step inner = new("p", "call", ["a"], Function: "pass");
        Dictionary<string, string> ports = new() { ["first"] = "p.value" };
        Dictionary<string, string> outputs = new() { ["early"] = "c.first" };
        if (pair)
        {
            ports.Add("second", "b");
            outputs.Add("late", "c.second");
        }
        string use = pair ? Pick("c.first", "c.second") : "c.first";
        Step Branch(string condition, string arg)
        {
            Step action = Effect("touch", arg);
            Step[] otherArm = pair || Next(2) == 0 ? [] : [Effect("other", arg)];
            return Next(2) == 0 ? new("choose", "if", [condition], Body: [action], Else: otherArm)
                : new("choose", "if", [condition], Body: otherArm, Else: [action]);
        }
        Step Serial(params Step[] body) => new("s", "serial", Body: body);
        Step sink = Effect("sink", use);
        Step[] relay = [inner];
        Step[] tail;
        switch (Next(7))
        {
            case 0: // The branch controls whether the call may publish anything.
                tail = [Serial(Branch(Pick("x", "y"), other), call), sink];
                break;
            case 1: // A failed helper effect leaves its independent port available.
                relay = [inner, Branch(Pick("p.value", "b"), "a")];
                tail = [Serial(call, sink)];
                break;
            case 2:
                tail = [Serial(call, Branch(use, other)), sink];
                break;
            case 3:
                tail = [Serial(Effect("gate", other), call),
                    new("choose", "if", [Pick("x", use)], Body: [sink])];
                break;
            case 4: // Failed selection matters even without an effect in either arm.
                relay = [new("empty", "if", ["b"], Body: [], Else: []), inner];
                tail = [Serial(call, sink)];
                break;
            case 5:
                tail = [new("group", "par", Body: [Serial(Effect("gate", other), call)]),
                    new("choose", "if", [use], Body: [], Else: [sink])];
                break;
            default: // No serial region. Both aliases may remain free.
                tail = [call, new("outer", "if", [other], Body: [Branch(use, input)], Else: [sink])];
                break;
        }
        return new([
            new("main", [], [x, y, .. tail], outputs),
            new("relay", ["a", "b"], relay, ports),
            Pass
        ]);
    }

    private static Function Pass => new("pass", ["v"], [], new() { ["value"] = "v" });

    // Count control regions across call boundaries. Functions have implicit parallel
    // bodies and calls are not control regions. The verifier checks acyclicity first.
    private static void Bounds(Source source, Flow graph)
    {
        if (graph.Nodes.Length > 6 ||
            graph.Nodes.Select(n => n.Resource).Where(r => r is not null and not "*").Distinct().Count() > 2)
            throw new InvalidDataException("Generated program exceeded node or resource bound.");
        var functions = source.Functions.ToDictionary(f => f.Name);
        Check(functions["main"].Body, 0);
        void Check(Step[] steps, int depth)
        {
            if (depth > 2) throw new InvalidDataException("Generated region nesting exceeds two.");
            foreach (var step in steps)
            {
                if (step.Function != null) Check(functions[step.Function].Body, depth);
                if (step.Body != null) Check(step.Body, depth + 1);
                if (step.Else != null) Check(step.Else, depth + 1);
            }
        }
    }
}
