// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad;

/// <summary>Validate the complete source, then expand only the occurrences rooted at main.</summary>
public static class Frontend
{
    // Include calls, blocks and aliases in the budget. Even a graph with no primitives
    // can require exponential work if an empty helper is called twice at each level.
    private const int MaxExpansion = 1024;
    private const int MaxDepth = 128;

    public static Source Parse(string json)
    {
        if (json is null)
            throw new InvalidDataException("Expected a JSON source document.");
        var source = Format.Parse<Source>(json);
        Validate(source);
        return source;
    }

    public static Flow Lower(Source source) => Lower(source, null);

    // Keep lowering independent of text snapshots. Only the compiler requests bound call paths.
    internal static Flow Lower(Source source, Action<Node, ImmutableArray<string>>? onEmit)
    {
        // Callers can construct or mutate the shared records without going through Parse.
        var definitions = Validate(source);
        var expansion = new Expansion(definitions, onEmit);
        var outputs = expansion.Invoke(definitions["main"], "main", [], []);
        return new Flow(1, expansion.Nodes.ToArray(), outputs);
    }

    private sealed record Definition(Function Function, string Path);

    private static void Identifier(string? name, string path)
    {
        if (string.IsNullOrEmpty(name) || char.IsAsciiDigit(name[0]) ||
            name.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c)))
            throw new InvalidDataException($"{path}: expected identifier [A-Za-z_][A-Za-z0-9_]*, got '{name}'.");
    }

    private static Dictionary<string, Definition> Validate(Source source)
    {
        if (source?.Functions is null)
            throw new InvalidDataException("/functions: expected an array of functions.");

        var definitions = new Dictionary<string, Definition>(StringComparer.Ordinal);
        for (int i = 0; i < source.Functions.Length; i++)
        {
            string path = $"/functions/{i}";
            var f = source.Functions[i];
            if (f?.Parameters is null || f.Body is null || f.Returns is null)
                throw new InvalidDataException($"{path}: expected a function with parameters, body and returns.");
            Identifier(f.Name, path + "/name");
            if (!definitions.TryAdd(f.Name, new Definition(f, path)))
                throw new InvalidDataException($"{path}/name: duplicate function '{f.Name}'.");
            foreach (string port in f.Returns.Keys)
                Identifier(port, path + "/returns");
        }
        if (!definitions.TryGetValue("main", out var main) || main.Function.Parameters.Length != 0)
            throw new InvalidDataException("/functions: expected a main function with zero parameters.");

        var validator = new Validator(definitions);
        foreach (var definition in definitions.Values)
            validator.Check(definition, 0, definition.Path);
        return definitions;
    }

    private static InvalidDataException ExpansionError(string path, string message) =>
        new($"{path}: {message}") { Data = { ["SourcePointer"] = path } };

    private readonly record struct Size(int Work, int Depth)
    {
        public Size IncludeStep(Size child, string path)
        {
            if (child.Work >= MaxExpansion - Work)
                throw ExpansionError(path, $"expansion exceeds {MaxExpansion} steps and aliases.");
            int depth = Math.Max(Depth, child.Depth + 1);
            if (depth > MaxDepth)
                throw ExpansionError(path, $"expanded depth exceeds {MaxDepth}.");
            return new Size(Work + 1 + child.Work, depth);
        }
    }

    private sealed class Validator(Dictionary<string, Definition> definitions)
    {
        private readonly Dictionary<string, Size> sizes = new(StringComparer.Ordinal);
        private readonly HashSet<string> active = new(StringComparer.Ordinal);

        // Memoize by definition, charge each call site separately. Check the traversal
        // depth before descending as well as the full depth of any cached subtree.
        public Size Check(Definition definition, int depth, string site)
        {
            var (f, path) = definition;
            if (sizes.TryGetValue(f.Name, out var known))
                return known;
            if (!active.Add(f.Name))
                throw new InvalidDataException($"{site}: recursive call to '{f.Name}'.");
            if (f.Parameters.Length > MaxExpansion - f.Returns.Count)
                throw ExpansionError(path, $"expansion exceeds {MaxExpansion} aliases.");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < f.Parameters.Length; i++)
            {
                string arg = f.Parameters[i];
                Identifier(arg, $"{path}/parameters/{i}");
                if (!ids.Add(arg))
                    throw new InvalidDataException($"{path}/parameters/{i}: duplicate parameter '{arg}'.");
            }
            var visible = new HashSet<string>(ids, StringComparer.Ordinal);
            var size = Body(f.Body, path + "/body", ids, visible, depth, f.Parameters.Length + f.Returns.Count);
            foreach (var (port, value) in f.Returns)
                Reference(visible, value, $"{path}/returns/{port}");

            active.Remove(f.Name);
            return sizes[f.Name] = size;
        }

        private static void Reference(HashSet<string> visible, string name, string path)
        {
            if (!visible.Contains(name))
                throw new InvalidDataException($"{path}: '{name}' is not a visible binding or result port.");
        }

        private Definition? CheckOperation(Step s, string at, HashSet<string> visible)
        {
            Definition? callee = null;
            if (s.Op == "call" && (s.Function is null || !definitions.TryGetValue(s.Function, out callee)))
                throw new InvalidDataException($"{at}/function: unknown function '{s.Function}'.");
            int arity = s.Op switch
            {
                "const" or "fail" or "read" or "serial" or "par" => 0,
                "check" or "write" or "opaque" or "if" or "copy" => 1,
                "add" or "sub" or "mul" or "div" or "mod" or "less" => 2,
                "choose" => 3,
                "call" => callee!.Function.Parameters.Length,
                _ => throw new InvalidDataException($"{at}/op: unknown operation '{s.Op}'.")
            };
            if ((s.Args?.Length ?? 0) != arity)
                throw new InvalidDataException($"{at}/args: '{s.Op}' expects {arity} argument(s).");
            for (int j = 0; j < (s.Op == "choose" ? 1 : arity); j++)
                Reference(visible, s.Args![j], $"{at}/args/{j}");

            Field("value", s.Value.HasValue, s.Op == "const");
            Field("resource", s.Resource is not null, s.Op is "read" or "write");
            Field("function", s.Function is not null, s.Op == "call");
            Field("body", s.Body is not null, s.Op is "serial" or "par" or "if" or "choose");
            if (s.Op != "if")
                Field("else", s.Else is not null, s.Op == "choose");
            if (s.Resource is not null)
                Identifier(s.Resource, at + "/resource");

            return callee;

            void Field(string field, bool present, bool required)
            {
                if (present != required)
                    throw new InvalidDataException(
                        $"{at}/{field}: '{s.Op}' {(required ? "requires" : "does not accept")} '{field}'.");
            }
        }

        private Size Body(Step[] steps, string path, HashSet<string> ids, HashSet<string> visible,
            int depth, int aliases = 0)
        {
            if (depth > MaxDepth)
                throw ExpansionError(path, $"nesting exceeds {MaxDepth}.");
            var size = new Size(aliases, 0);
            for (int i = 0; i < steps.Length; i++)
            {
                string at = $"{path}/{i}";
                var s = steps[i] ?? throw new InvalidDataException($"{at}: expected a step.");
                Identifier(s.Id, at + "/id");
                if (!ids.Add(s.Id))
                    throw new InvalidDataException($"{at}/id: duplicate step or parameter '{s.Id}'.");

                var callee = CheckOperation(s, at, visible);
                var child = new Size(0, 0);
                if (callee is not null)
                {
                    child = Check(callee, depth + 1, at);
                    foreach (string port in callee.Function.Returns.Keys)
                        visible.Add($"{s.Id}.{port}");
                }
                else if (s.Op is "if" or "choose")
                {
                    // Names are unique across both arms, visibility is local to each.
                    var yes = new HashSet<string>(visible, StringComparer.Ordinal);
                    child = Body(s.Body!, at + "/body", ids, yes, depth + 1);
                    if (s.Else is not null)
                    {
                        var no = new HashSet<string>(visible, StringComparer.Ordinal);
                        var other = Body(s.Else, at + "/else", ids, no, depth + 1);
                        if (s.Op == "choose")
                        {
                            Reference(yes, s.Args![1], at + "/args/1");
                            Reference(no, s.Args[2], at + "/args/2");
                            visible.Add(s.Id);
                        }
                        child = new Size(child.Work + other.Work, Math.Max(child.Depth, other.Depth));
                    }
                }
                else if (s.Body is not null)
                    child = Body(s.Body, at + "/body", ids, visible, depth + 1);
                else
                    visible.Add(s.Id);

                size = size.IncludeStep(child, at);
            }
            return size;
        }
    }

    private sealed class Expansion(Dictionary<string, Definition> definitions,
        Action<Node, ImmutableArray<string>>? onEmit)
    {
        public List<Node> Nodes { get; } = [];
        private ImmutableArray<string> callSites = [];
        private readonly List<string> success = [];
        // A first serial child has no prior success edges but still owes completion.
        private int serialDepth;

        private void Emit(Node node)
        {
            Nodes.Add(node);
            onEmit?.Invoke(node, callSites);
        }

        public Dictionary<string, string> Invoke(Definition definition, string prefix, string[] inputs, Guard[] guards)
        {
            var (f, path) = definition;
            var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < inputs.Length; i++)
                bindings.Add(f.Parameters[i], inputs[i]);

            Body(f.Body, f.Name, path + "/body", prefix, bindings, guards, serial: f.Serial);
            return f.Returns.ToDictionary(p => p.Key, p => bindings[p.Value], StringComparer.Ordinal);
        }

        private void Body(Step[] steps, string function, string path, string prefix,
            Dictionary<string, string> bindings, Guard[] guards, bool serial)
        {
            if (serial)
                serialDepth++;
            int inherited = success.Count;
            for (int i = 0; i < steps.Length; i++)
            {
                var s = steps[i];
                string id = $"{prefix}/{s.Id}";
                string at = $"{path}/{i}";
                string[] inputs = s.Op == "choose" ? [bindings[s.Args![0]]] :
                    s.Args?.Select(arg => bindings[arg]).ToArray() ?? [];
                int first = Nodes.Count;
                switch (s.Op)
                {
                    case "call":
                        var caller = callSites;
                        if (onEmit != null) callSites = caller.Add(at + "/function");
                        var outputs = Invoke(definitions[s.Function!], id, inputs, guards);
                        // Permission copies below are emitted at the call in the caller.
                        callSites = caller;
                        foreach (var (port, producer) in outputs)
                        {
                            // A forwarded parameter can be ready even when the call
                            // is disabled. Give only these ports their own permission.
                            string result = serialDepth > 0 && !producer.StartsWith(id + "/", StringComparison.Ordinal)
                                ? Copy($"{id}/$port/{port}", producer)
                                : producer;
                            bindings.Add($"{s.Id}.{port}", result);
                        }
                        break;
                    case "serial":
                    case "par":
                        Body(s.Body!, function, at + "/body", id, bindings, guards, s.Op == "serial");
                        break;
                    case "choose":
                        var yes = new Dictionary<string, string>(bindings, StringComparer.Ordinal);
                        var no = new Dictionary<string, string>(bindings, StringComparer.Ordinal);
                        Body(s.Body!, function, at + "/body", prefix, yes,
                            [.. guards, new Guard(inputs[0], true)], serial: false);
                        Body(s.Else!, function, at + "/else", prefix, no,
                            [.. guards, new Guard(inputs[0], false)], serial: false);
                        // A select needs the decision and just one value. An enclosing serial
                        // successor still inherits every selected operation for completion.
                        Emit(new(id, function, at, "select", [inputs[0], yes[s.Args![1]], no[s.Args[2]]],
                            null, null, [.. guards], [.. success], []));
                        bindings.Add(s.Id, id);
                        break;
                    case "if":
                        Body(s.Body!, function, at + "/body", id, new(bindings),
                            [.. guards, new Guard(inputs[0], true)], serial: false);
                        if (s.Else is not null)
                            Body(s.Else, function, at + "/else", id, new(bindings),
                                [.. guards, new Guard(inputs[0], false)], serial: false);
                        // With no descendant to carry a failed guard, the condition
                        // itself must settle before the next serial sibling can run.
                        if (serialDepth > 0 && Nodes.Count == first)
                            Copy(id, inputs[0]);
                        break;
                    default:
                        string? resource = s.Op == "opaque" ? "*" : s.Resource;
                        Emit(new Node(id, function, at, s.Op, inputs, s.Value, resource,
                            [.. guards], [.. success], Conflicts(resource)));
                        bindings.Add(s.Id, id);
                        break;
                }

                string Copy(string name, string input)
                {
                    Emit(new Node(name, function, at, "copy", [input], null, null,
                        [.. guards], [.. success], []));
                    return name;
                }

                // Only subsequent siblings of this serial block inherit the entire
                // subtree. The runtime treats skipped predecessors as neutral.
                if (serial)
                    for (int j = first; j < Nodes.Count; j++)
                        success.Add(Nodes[j].Id);
            }
            success.RemoveRange(inherited, success.Count - inherited);
            if (serial)
                serialDepth--;
        }

        private string[] Conflicts(string? resource) => resource is null ? [] :
            Nodes.Where(n => n.Resource is not null &&
                (resource == "*" || n.Resource == "*" || n.Resource == resource))
                .Select(n => n.Id).ToArray();
    }
}
