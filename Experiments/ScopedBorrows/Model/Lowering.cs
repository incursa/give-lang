// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Give.ScopedTrial;

/// <summary>Argument numbers are one-based. Zero denotes the one explicitly
/// materialized owned value from the preceding stage.</summary>
public sealed class Stage
{
    internal Stage(NamedPlan body, ImmutableArray<int> sources) => (Body, Sources) = (body, sources);
    public NamedPlan Body { get; }
    public ImmutableArray<int> Sources { get; }
    public EntryPackage Package() => new([Body], [Body.Name]);
}

public sealed partial class ScopeModule
{
    // This trial lowers a bounded, pure call family. It never places a loan,
    // thunk environment, or an unresolved private record on an entry boundary.
    private sealed record Value(string Type, int Id, ImmutableArray<Value> Fields = default);

    public sealed class Callback
    {
        public ImmutableArray<string> Parameters { get; }
        public Stage Complete { get; }
        private readonly string entry;
        private readonly List<Activity> graph = [];
        private readonly Value[] root;
        private readonly int result;
        private int work;

        internal Callback(ScopeModule module, string name)
        {
            if (!Name(name) || !module.rules.TryGetValue(name, out var fn)) throw Error("Unknown callback.");
            if (!Scalar(fn.Output) || fn.Output == "view" || !fn.Inputs.All(Scalar))
                throw Error($"Cannot publish {fn.Output} or admit a record into this callback.");
            entry = name;
            Parameters = fn.Inputs;
            var args = Parameters.Select((type, i) =>
                Add(Form.Argument, "Parameter", type == "view" ? "bytes" : type, [], i)).ToArray();
            for (int i = 0; i < args.Length; i++)
                if (Parameters[i] == "view")
                {
                    var origin = args[i];
                    var length = Add(Form.Apply, "ByteCount", "int", [origin]);
                    var start = Add(Form.Constant, "Const", "int", [], 0);
                    args[i] = Add(Form.Apply, "Slice", "view", [origin, start, length]);
                }
            root = Expand(module, fn, args);
            result = root[fn.Result].Id;
            Complete = StageFor(result, 0, false);
        }

        // A caller may finish synchronously, defer the whole result, or
        // specifically commit a named scalar before leaving. Retain alone
        // produces a deferred computation. Its result becomes owned only
        // after that computation actually completes.
        public (Stage? Before, Stage After) Split(int? materialize = null)
        {
            int frozen = 0;
            if (materialize is int id)
            {
                if (id <= 0 || id >= root.Length || root[id] is not { Id: > 0, Type: "int" or "bytes" or "bool" })
                    throw Error("Materialize one owned scalar, never a view or a record.");
                frozen = root[id].Id;
                if (!SafeToPrepare(frozen))
                    throw Error("Preparing this value could force an unused computation or precede an earlier failure.");
            }
            var after = StageFor(result, frozen, true);
            return (frozen == 0 ? null : StageFor(frozen, 0, false), after);
        }

        private enum Prefix { Total, Prepared, Uncertain }

        // Prove a demand prefix, not mere reachability. A valid split must
        // reach this computation on every path before an independent fault.
        // A false negative here means "finish synchronously".
        private bool SafeToPrepare(int frozen)
        {
            var state = new Prefix[graph.Count + 1];
            for (int id = 1; id <= result; id++)
            {
                if (id == frozen) { state[id] = Prefix.Prepared; continue; }
                var step = graph[id - 1];
                if (step.Form is Form.Argument or Form.Constant) continue;
                var inputs = step.Inputs;
                Prefix first = state[inputs[0]];
                if (step.Form == Form.Select)
                {
                    var yes = state[inputs[1]];
                    var no = state[inputs[2]];
                    state[id] = first != Prefix.Total ? first : yes == no ? yes : Prefix.Uncertain;
                    continue;
                }
                if (step.Name == "Require")
                {
                    // A failed check never reaches its value.
                    state[id] = first == Prefix.Prepared ? first : Prefix.Uncertain;
                    continue;
                }
                state[id] = step.Name is "Less" or "Greater" or "Same" or "Truth" or "Flag" or "ByteCount"
                    ? Prefix.Total : Prefix.Uncertain;
                foreach (int input in inputs)
                    if (state[input] != Prefix.Total) { state[id] = state[input]; break; }
            }
            return state[result] == Prefix.Prepared;
        }

        private Stage StageFor(int output, int frozen, bool later)
        {
            // Compute a backward slice *after* call and field substitution.
            // Include the test, both alternatives and every validator. A
            // suspended scalar that may still need an owner cannot escape.
            var used = new bool[graph.Count + 1];
            used[output] = true;
            for (int i = output; i > 0; i--)
                if (used[i] && i != frozen)
                    foreach (int input in graph[i - 1].Inputs) used[input] = true;
            var ports = ImmutableArray.CreateBuilder<int>();
            var steps = ImmutableArray.CreateBuilder<Activity>();
            var map = new int[used.Length];
            for (int id = 1; id <= Parameters.Length; id++)
                if (used[id] && id != frozen)
                {
                    if (later && Parameters[id - 1] == "view")
                        throw Error($"Deferred result still needs borrowed input {id}. Finish it or retain selected bytes before leaving.");
                    AddArgument(id, id);
                }
            if (frozen != 0 && used[frozen]) AddArgument(frozen, 0);
            for (int id = Parameters.Length + 1; id <= output; id++)
                if (used[id] && id != frozen)
                {
                    var original = graph[id - 1];
                    map[id] = steps.Count + 1;
                    steps.Add(original with { Id = map[id], Inputs = [.. original.Inputs.Select(n => map[n])] });
                }
            var plan = Plan.Create(steps.DrainToImmutable(), map[output]);
            var stage = new Stage(new("Scope." + entry, plan), ports.DrainToImmutable());
            _ = stage.Package(); // Recheck against the ordinary deployment model.
            return stage;

            void AddArgument(int id, int origin)
            {
                map[id] = steps.Count + 1;
                steps.Add(new(map[id], Form.Argument, "Parameter", graph[id - 1].Type, [], [], [], Literal: ports.Count));
                ports.Add(origin);
            }
        }

        private void Charge()
        {
            if (++work > 4096) throw Error("Trial specialization exceeds 4096 visits. No runtime iteration limit is implied.");
        }

        private Value Add(Form form, string name, string type, Value[] inputs, int? literal = null)
        {
            Charge();
            graph.Add(new(graph.Count + 1, form, name, type, [.. inputs.Select(s => s.Id)], [], [], Literal: literal));
            return new(type, graph.Count);
        }

        private Value Merge(Value test, Value value, Value? alternate = null)
        {
            Charge();
            if (value.Id == 0)
            {
                var fields = ImmutableArray.CreateBuilder<Value>();
                for (int i = 0; i < value.Fields.Length; i++)
                    fields.Add(Merge(test, value.Fields[i], alternate?.Fields[i]));
                return new(value.Type, 0, fields.DrainToImmutable());
            }
            return alternate == null
                ? Add(Form.Apply, "Require", value.Type, [test, value])
                : Add(Form.Select, "Select", value.Type, [test, value, alternate]);
        }

        private Value[] Expand(ScopeModule module, Rule fn, Value[] actuals)
        {
            Charge();
            var types = module.signatures[fn.Name];
            var values = new Value[types.Length];
            actuals.CopyTo(values, 1);
            int id = actuals.Length;
            foreach (var item in fn.Code)
            {
                Charge();
                id++;
                var args = item.Inputs.Select(i => values[i]).ToArray();
                string op = item.Op, type = types[id];
                if (op.StartsWith("call.", StringComparison.Ordinal))
                    values[id] = Call(op[5..], args);
                else if (op.StartsWith("new.", StringComparison.Ordinal))
                {
                    var product = new Value(type, 0, [.. args]);
                    values[id] = module.products[type].Validator is { } name
                        ? Merge(Flag(Call(name, args)), product) : product;
                }
                else if (op.StartsWith("field.", StringComparison.Ordinal))
                {
                    var receiver = args[0];
                    var fields = module.products[receiver.Type].Fields;
                    int n = 0;
                    while (fields[n].Name != op[6..]) n++;
                    values[id] = receiver.Fields[n];
                }
                else if (op == "Less")
                {
                    var bit = Add(Form.Apply, "Less", "int", args);
                    values[id] = Add(Form.Apply, "Truth", "bool", [bit]);
                }
                else if (op == "Require") values[id] = Merge(Flag(args[0]), args[1]);
                else if (op == "Select") values[id] = Merge(Flag(args[0]), args[1], args[2]);
                else values[id] = Add(op == "Const" ? Form.Constant : Form.Apply, op, type, args, item.Literal);
            }
            return values;

            Value Flag(Value value) => Add(Form.Apply, "Flag", "int", [value]);
            Value Call(string target, Value[] arguments)
            {
                var body = module.rules[target];
                return Expand(module, body, arguments)[body.Result];
            }
        }
    }

    public Callback Bind(string name) => new(this, name);
}
