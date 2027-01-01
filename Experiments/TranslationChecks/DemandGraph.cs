// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace TranslationChecks;

// An independent semantics for a small, closed fragment. No compiler analyses,
// liveness masks, simplifier output or inferred argument sets are trusted.
internal sealed partial class DemandGraph
{
    internal const int MaxDefinitions = 64;
    internal sealed class Unsupported(string reason) : Exception(reason);
    private static void Need(bool ok, string why)
    {
        if (!ok) throw new Unsupported(why);
    }

    private int fuel;
    private int bytes;
    private int depth;
    private readonly EntryPackage package;
    private readonly Dictionary<string, Plan> bodies;
    internal DemandGraph(EntryPackage model, int fuel = 65536, int bytes = 2 << 20)
    {
        package = model;
        this.fuel = fuel;
        this.bytes = bytes;
        Need(model.Definitions.Length <= MaxDefinitions, "definition bound");
        bodies = model.Definitions.ToDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
    }

    private void Spend(int n)
    {
        Need(n <= fuel, "graph budget");
        fuel -= n;
    }

    private void Debit(int n)
    {
        Need(n <= bytes, "literal budget");
        bytes -= n;
    }

    private abstract class Value;
    // Identity is significant. In particular, two visits to a shared loop are
    // different from visits to two loops with identical syntax.
    private sealed class Node(string op, string type, Node[] children, int? number = null,
        ByteConstant? data = null, string? text = null) : Value
    {
        internal readonly string Op = op, Type = type;
        internal readonly Node[] Children = children;
        internal readonly int? Number = number;
        internal readonly ByteConstant? Data = data;
        internal readonly string? Text = text;
    }
    private readonly record struct Guard(Node Test, bool Positive);
    private sealed class Product(Lazy<Value>[] fields, Guard[] guards) : Value
    {
        internal readonly Lazy<Value>[] Fields = fields;
        internal readonly Guard[] Guards = guards;
    }
    private static Node Scalar(Value value) => value as Node ?? throw new Unsupported("non-scalar operand");
    private static Node Number(int n, string type) => new("#", type, [], n);

    private Value Invoke(string body, Lazy<Value>[] args, bool insideStep, Guard[] granted)
    {
        var plan = bodies[body];
        Need(plan.Roots is [var only] && only == plan.Result, "completion");
        Spend(1 + plan.Steps.Length);
        var cells = new Lazy<Value>[plan.Steps.Length + 1];
        foreach (var s in plan.Steps)
        {
            var a = s.Activity;
            Need(s.Previous == null && s.Predecessors.IsDefaultOrEmpty && a.After.IsEmpty &&
                a.Effect == Effect.Pure && a.Inputs.Length <= 16 && a.Guards.Length <= 16, "order or arity");
            Spend(a.Inputs.Length + a.Guards.Length);
            if (a.Form == Form.Argument)
            {
                Need(a.Guards.IsEmpty && a.Literal == a.Id - 1 && a.Id <= args.Length, "argument");
                cells[a.Id] = args[a.Id - 1];
            }
            else cells[a.Id] = new(() => Build(a));
        }
        return cells[plan.Result].Value;

        Value Build(Activity a)
        {
            Need(depth < 96, "expansion depth");
            depth++;
            Spend(1);
            // Strict arithmetic demands its left operand first. Follow only
            // that edge in this body, stopping before crossing any guard.
            // Build bottom up through the original memo cells, so a shared
            // child stays shared and no arithmetic is reassociated.
            Stack<Lazy<Value>>? chain = null;
            var cursor = a;
            while (cursor is { Form: Form.Apply, Type: "int", Name: "Add" or "Sub" or "Mul",
                               Guards.IsEmpty: true, Inputs.Length: 2 })
            {
                int left = cursor.Inputs[0];
                if (cells[left].IsValueCreated) break;
                Spend(1);
                (chain ??= new()).Push(cells[left]);
                cursor = plan.Steps[left - 1].Activity;
            }
            if (chain != null)
                while (chain.TryPop(out var cell)) _ = cell.Value;

            List<Guard> path = [];
            foreach (int id in a.Guards)
            {
                var g = Scalar(cells[Math.Abs(id)].Value);
                if (g.Number is int yes) Need((yes != 0) == (id > 0), "demanded skipped guard");
                else path.Add(new(g, id > 0));
            }
            var guards = path.ToArray();
            var inputs = a.Inputs.Select(i => cells[i]).ToArray();
            Value value = Expand(a, inputs, guards);
            depth--;
            if (guards.Length == 0) return value;
            if (value is Product p)
            {
                Need(p.Guards.Length == 0 || p.Guards.SequenceEqual(guards), "nested product conditions");
                return new Product(p.Fields, guards);
            }
            var result = Scalar(value);
            for (int i = guards.Length - 1; i >= 0; i--)
                result = new(guards[i].Positive ? "+guard" : "-guard", a.Type, [guards[i].Test, result]);
            return result;
        }

        Value Expand(Activity a, Lazy<Value>[] inputs, Guard[] guards)
        {
            if (a.Form == Form.Constant)
            {
                if (a.Type == "text" && a.Text is { } text)
                {
                    Need(text.Length <= bytes, "literal budget");
                    Debit(System.Text.Encoding.UTF8.GetByteCount(text));
                    return new Node("text", a.Type, [], text: text);
                }
                if (a.Type == "bytes" && a.Bytes is { } data)
                {
                    Debit(data.Length);
                    return new Node("bytes", a.Type, [], data: data);
                }
                if (a.Type is "int" or "bool" or "char" && a.Literal is int literal) return Number(literal, a.Type);
                throw new Unsupported("constant type");
            }
            if (a.Form == Form.Select)
            {
                var test = Scalar(inputs[0].Value);
                if (test.Number is int n) return inputs[n == 0 ? 2 : 1].Value;
                return new Node("select", a.Type, [test, Scalar(inputs[1].Value), Scalar(inputs[2].Value)]);
            }
            Need(a.Form == Form.Apply, "activity form");
            if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                Spend(granted.Length + guards.Length);
                return Invoke(a.Name[5..], inputs, insideStep, [.. granted, .. guards]);
            }
            if (a.Name == "Record") return new Product(inputs, []);
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
            {
                if (inputs[0].Value is not Product owner) throw new Unsupported("opaque record");
                // A guarded shell can be projected only after these very predicate
                // cells succeeded here or on entry to the enclosing calls.
                Spend(owner.Guards.Length * (granted.Length + guards.Length));
                Need(owner.Guards.All(g => granted.Contains(g) || guards.Contains(g)), "projection conditions");
                var port = plan.Steps[a.Inputs[0] - 1].Activity.Type;
                Spend(port.Length);
                var fields = RecordLayout.Ports(port).First().Layout.Fields;
                int offset = int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                for (int i = 0; i < fields.Length; i++)
                    if (fields[i].Offset == offset) return owner.Fields[i].Value;
                throw new Unsupported("unknown field");
            }
            if (ScalarPlan.FoldName(a.Name) != null)
            {
                // EntryPackage verified (state, int) -> state and a closed,
                // pure, non-iterating step. Keep the fold opaque. Source and
                // range validation precede the seed, even at length zero.
                Need(!insideStep && a.Type is "int" or "long" && inputs.Length == 2, "fold shape");
                return new Node(a.Name, a.Type, [Scalar(inputs[0].Value), Scalar(inputs[1].Value)]);
            }
            if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal))
            {
                var bound = Scalar(inputs[0].Value);
                var seed = Scalar(inputs[1].Value);
                Need(!insideStep && a.Type is "int" or "text" && bound.Type == "int", "loop shape");
                // One open transition, for arbitrary state and index. A used
                // capture refers to its actual outer thunk, never its ordinal.
                // The boundary distinguishes captured work from per-visit work.
                var formals = new Lazy<Value>[inputs.Length];
                formals[0] = new(() => new Node("state", a.Type, []));
                formals[1] = new(() => new Node("index", "int", []));
                for (int i = 2; i < inputs.Length; i++)
                {
                    var source = inputs[i];
                    formals[i] = new(() =>
                    {
                        var captured = Scalar(source.Value);
                        return new Node("capture", captured.Type, [captured]);
                    });
                }
                var step = Scalar(Invoke(a.Name[8..], formals, true, []));
                return new Node(a.Name, a.Type, [bound, seed, step]);
            }
            var children = inputs.Select(i => Scalar(i.Value)).ToArray();
            if (a.Name == "IterationResult" && insideStep) return new Node(a.Name, a.Type, children);
            // Match wide seeds and checked observations structurally. Keep both
            // words of Const64 in order and never feed long values to the int
            // literal, range or arithmetic substitution rules.
            if (package.UsesRetainedFolds && !insideStep &&
                (a.Type, a.Name) is ("long", "Const64" or "Sub" or "Div") or ("int", "Narrow"))
                return new Node(a.Name, a.Type, children);
            Need(a.Type is "int" or "bool" or "char" or "bytes" or "text", "unsupported result type");
            if (a.Name == "ColumnCount.int" && children[0].Data is { } literalBytes)
            {
                Debit(literalBytes.Length);
                try { return Number(OwnedColumn.Count("int", literalBytes.ToArray(), n => Debit(checked((int)n))), "int"); }
                catch (InvalidDataException) { /* Keep the potentially failing operation intact. */ }
            }
            if (children.Length == 1 && children[0].Op == "#" && children[0].Number is int flag &&
                a.Name is "Flag" or "Truth")
                return Number(flag == 0 ? 0 : 1, a.Type);
            if (children.Length == 2 && children[0].Op == "#" && children[1].Op == "#" &&
                children[0].Number is int x && children[1].Number is int y)
            {
                bool? result = a.Name switch
                {
                    "Same" => x == y, "Different" => x != y, "Greater" => x > y,
                    "Less" => x < y, "AtMost" => x <= y, "AtLeast" => x >= y, _ => null
                };
                if (result is bool b) return Number(b ? 1 : 0, a.Type);
            }
            // Keep UTF-16 length, scalar count and checked slicing distinct.
            // Compare their ordered producers without evaluating any text.
            Need(a.Name is "Length" or "CodePointCount" or "CodePointRange" or
                "Concat" or "FormatInt" or "CastChecked" or "Copy" or "Require" or "ColumnCount.int" or "ColumnGet.int" or
                "Add" or "Sub" or "Mul" or "Div" or "Mod" or "Same" or "Different" or "Greater" or
                "Less" or "AtMost" or "AtLeast" or "Flag" or "Truth" or "Not", "operation " + a.Name);
            var node = new Node(a.Name, a.Type, children);
            if (!insideStep && (a.Name == "ColumnGet.int" || Arithmetic(node)))
                sites.Add(node, new(body, a.Id, guards));
            return node;
        }
    }

    private Node Root(string name)
    {
        // Equal types do not make distinct public inputs interchangeable.
        var args = bodies[name].Steps.TakeWhile(s => s.Activity.Form == Form.Argument)
            .Select(s => new Lazy<Value>(() => new Node($"input.{s.Activity.Id}", s.Activity.Type, [])))
            .ToArray();
        return Scalar(Invoke(name, args, false, []));
    }

    internal bool Matches(DemandGraph other, string name)
    {
        HashSet<string> steps = new(StringComparer.Ordinal);
        var forward = new Dictionary<Node, Node>();
        var reverse = new Dictionary<Node, Node>();
        var work = new Stack<(Node, Node)>();
        work.Push((Root(name), other.Root(name)));
        while (work.TryPop(out var pair))
        {
            Spend(1);
            var (x, y) = pair;
            bool substitute = x.Type == "int" && Arithmetic(y) &&
                (x.Op == "ColumnGet.int" || Binary(x) && y.Op == "Copy");
            if (!substitute && (x.Op != y.Op || x.Type != y.Type || x.Number != y.Number ||
                x.Children.Length != y.Children.Length))
                return false;
            if (x.Op == "#") continue;
            if (forward.TryGetValue(x, out var matched))
            {
                if (matched != y) return false;
                continue;
            }
            if (!reverse.TryAdd(y, x) || x.Text != y.Text || !Equals(x.Data, y.Data)) return false;
            forward.Add(x, y);
            if (ScalarPlan.FoldName(x.Op) is { } step) steps.Add(step);
            if (substitute)
            {
                if (!other.sites.TryGetValue(y, out var site) ||
                    Replacement(name, x, y, site, reverse) is not { } retained) return false;
                work.Push(retained);
            }
            else
            {
                for (int i = 0; i < x.Children.Length; i++) work.Push((x.Children[i], y.Children[i]));
            }
        }
        // Equal validated sources and strict seeds establish the same start.
        // At each position the same index or octet and the same integer state
        // enter identical closed code, hence the same fault or next state.
        // Require the full closure even when the source is empty.
        if (steps.Count != 0)
            Need(ProtectedClosures.SameBodies(package, other.package, steps, ref fuel, ref bytes),
                "fold closure changed or exceeded budget");
        return true;
    }
}
