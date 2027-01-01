// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Give.ScopedTrial;

// In-memory authoring API, independent of source spelling and the host. Input
// slots start at 1, followed by instructions in topological order. These
// open terms are never serialized as ordinary plans.
public sealed record Member(string Name, string Type);
public sealed record Product(string Name, bool Scoped, ImmutableArray<Member> Fields, string? Validator = null);
public sealed record Instruction(string Op, ImmutableArray<int> Inputs, int? Literal = null);
public sealed record Rule(string Name, ImmutableArray<string> Inputs, string Output,
    ImmutableArray<Instruction> Code, int Result);

public sealed partial class ScopeModule
{
    private readonly Dictionary<string, Product> products = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Rule> rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> signatures = new(StringComparer.Ordinal);

    private static InvalidDataException Error(string message) => new("Scope trial: " + message);
    private static bool Scalar(string type) => type is "int" or "bool" or "view" or "bytes";
    private static bool Name(string name) => name is { Length: > 0 and <= 128 } &&
        !char.IsDigit(name[0]) && name.All(c => c == '_' || char.IsAsciiLetterOrDigit(c));
    private bool Known(string type) => Scalar(type) || type != null && products.ContainsKey(type);

    public ScopeModule(IEnumerable<Product> layouts, IEnumerable<Rule> definitions)
    {
        foreach (var p in layouts)
            if (p == null || !Name(p.Name) || Scalar(p.Name) || !products.TryAdd(p.Name, p) ||
                p.Fields.IsDefaultOrEmpty || p.Fields.Length > 64)
                throw Error("Invalid record layout.");
        foreach (var fn in definitions)
            if (fn == null || !Name(fn.Name) || Known(fn.Name) || !rules.TryAdd(fn.Name, fn) || !Known(fn.Output) ||
                fn.Inputs.IsDefault || fn.Inputs.Length > 32 || !fn.Inputs.All(Known) ||
                fn.Code.IsDefault || fn.Code.Length + fn.Inputs.Length > 256)
                throw Error($"Invalid signature or size at {fn?.Name}.");

        // Closed layout and call graphs. Validate unused declarations too.
        foreach (var p in products.Values)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in p.Fields)
            {
                if (f == null || !Name(f.Name) || !Known(f.Type) || !seen.Add(f.Name))
                    throw Error($"Invalid field {p.Name}.{f?.Name}.");
                if (!p.Scoped && (f.Type == "view" || products.GetValueOrDefault(f.Type)?.Scoped == true))
                    throw Error($"A field of type {f.Type} needs a scoped record: {p.Name}.{f.Name}.");
            }
            if (p.Validator is string v && (!rules.TryGetValue(v, out var check) || check.Output != "bool" ||
                !check.Inputs.SequenceEqual(p.Fields.Select(f => f.Type))))
                throw Error($"Invalid validator for {p.Name}.");
        }
        Acyclic(products.Keys, name => products[name].Fields.Select(f => f.Type).Where(products.ContainsKey));

        var references = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fn in rules.Values)
        {
            var calls = references[fn.Name] = [];
            var types = new List<string> { "" };
            types.AddRange(fn.Inputs);
            foreach (var op in fn.Code)
            {
                if (op == null || string.IsNullOrEmpty(op.Op) || op.Inputs.IsDefault || op.Inputs.Length > 64 ||
                    op.Inputs.Any(id => id < 1 || id >= types.Count) || (op.Op == "Const") != op.Literal.HasValue)
                    throw Error($"Invalid operand or literal in {fn.Name} at {types.Count}.");
                var args = op.Inputs.Select(id => types[id]).ToArray();
                types.Add(Type(op.Op, args, calls) ?? throw Error(
                    $"Invalid {op.Op}({string.Join(", ", args)}) in {fn.Name} at {types.Count}."));
            }
            if (fn.Result <= 0 || fn.Result >= types.Count || types[fn.Result] != fn.Output)
                throw Error($"Incorrect result for {fn.Name}.");
            signatures.Add(fn.Name, [.. types]);
        }
        Acyclic(rules.Keys, name => references[name]);
    }

    private static void Acyclic(IEnumerable<string> names, Func<string, IEnumerable<string>> edges)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        int Visit(string name)
        {
            if (depths.TryGetValue(name, out int depth)) return depth;
            if (active.Count == 64 || !active.Add(name)) throw Error($"Cyclic or deep dependency at {name}.");
            depth = 1 + edges(name).Select(Visit).DefaultIfEmpty().Max();
            if (depth > 64) throw Error($"Deep dependency at {name}.");
            active.Remove(name);
            return depths[name] = depth;
        }
        foreach (string name in names) Visit(name);
    }

    private string? Type(string op, string[] args, List<string> calls)
    {
        if (op.StartsWith("call.", StringComparison.Ordinal) && rules.TryGetValue(op[5..], out var f) &&
            args.SequenceEqual(f.Inputs))
        {
            calls.Add(f.Name);
            return f.Output;
        }
        if (op.StartsWith("new.", StringComparison.Ordinal) && products.TryGetValue(op[4..], out var p) &&
            args.SequenceEqual(p.Fields.Select(field => field.Type)))
        {
            if (p.Validator != null) calls.Add(p.Validator);
            return p.Name;
        }
        if (op.StartsWith("field.", StringComparison.Ordinal) && args is [var product] &&
            products.TryGetValue(product, out var layout))
            return layout.Fields.FirstOrDefault(member => member.Name == op[6..])?.Type;
        return op switch
        {
            "Const" when args.Length == 0 => "int",
            "Add" or "Sub" or "Mul" or "Div" when args is ["int", "int"] => "int",
            "Less" or "Greater" or "Same" when args is ["int", "int"] => "bool",
            "Truth" when args is ["int"] => "bool",
            "ByteCount" when args is ["view" or "bytes"] => "int",
            "ByteAt" when args is ["view" or "bytes", "int"] => "int",
            "Slice" when args is ["view" or "bytes", "int", "int"] => "view",
            "Retain" when args is ["view"] => "bytes",
            "Require" when args is ["bool", var output] => output,
            "Select" when args is ["bool", var yes, var no] && yes == no => yes,
            _ => null
        };
    }
}
