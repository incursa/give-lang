// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

/// <summary>One canonical, fully drained observation for a source program and fault set.</summary>
public static class Reference
{
    public static Observation Evaluate(Source source, string[] faults)
    {
        if (source?.Functions is null || faults is null)
            throw new InvalidDataException("Expected functions and a fault set.");

        var functions = new Dictionary<string, Function>(StringComparer.Ordinal);
        foreach (var f in source.Functions)
        {
            if (f is null || !Identifier(f.Name) || f.Parameters is null || f.Body is null || f.Returns is null)
                throw new InvalidDataException($"Malformed function '{f?.Name}'.");
            if (!functions.TryAdd(f.Name, f))
                throw new InvalidDataException($"Duplicate function '{f.Name}'.");
        }

        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in faults)
        {
            if (string.IsNullOrEmpty(id))
                throw new InvalidDataException("Expected a nonempty effect occurrence ID.");
            remaining.Add(id);
        }

        var state = new Evaluation(functions, remaining);
        return state.Run();
    }

    private static bool Identifier(string? name) =>
        !string.IsNullOrEmpty(name) && !char.IsAsciiDigit(name[0]) &&
        name.All(c => c == '_' || char.IsAsciiLetterOrDigit(c));

    private sealed class Evaluation(Dictionary<string, Function> functions, HashSet<string> remaining)
    {
        private readonly Dictionary<string, int> world = new(StringComparer.Ordinal);
        private readonly List<Event> effects = [];
        private readonly List<Failure> failures = [];
        private readonly HashSet<string> active = [];
        private readonly HashSet<string> visited = [];

        public Observation Run()
        {
            var (ports, _) = Invoke("main", [], "main", true);
            if (remaining.Count != 0)
                throw new InvalidDataException($"No such effect occurrence: '{remaining.First()}'.");

            // Also check unused definitions without allowing any primitive to run.
            foreach (var f in functions.Values)
                if (!visited.Contains(f.Name))
                    Invoke(f.Name, new int?[f.Parameters.Length], f.Name, false);

            var values = ports.Where(p => p.Value.HasValue)
                .ToDictionary(p => p.Key, p => p.Value!.Value, StringComparer.Ordinal);
            return new(values, Normalize(effects), failures.OrderBy(f => f.Id, StringComparer.Ordinal).ToArray(), world);
        }

        // Null means no value was produced. A missing argument affects only its consumers.
        // Publish each available port independently. A strict successor also requires
        // every export (including forwarded parameters) and the whole body to succeed.
        private (Dictionary<string, int?> Ports, bool Success) Invoke(
            string name, int?[] args, string path, bool enabled)
        {
            if (!functions.TryGetValue(name, out var f))
                throw new InvalidDataException($"{path}: unknown function '{name}'.");
            if (args.Length != f.Parameters.Length)
                throw new InvalidDataException($"{path}: expected {f.Parameters.Length} arguments for '{name}'.");
            if (!active.Add(name))
                throw new InvalidDataException($"{path}: recursive call to '{name}'.");

            var names = new HashSet<string>(StringComparer.Ordinal);
            var locals = new Dictionary<string, int?>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                string parameter = f.Parameters[i];
                if (!Identifier(parameter) || !names.Add(parameter))
                    throw new InvalidDataException($"{path}: invalid or duplicate parameter '{parameter}'.");
                locals.Add(parameter, args[i]);
            }

            bool success = Block(f.Body, path, locals, names, enabled, serial: f.Serial);
            var ports = new Dictionary<string, int?>(StringComparer.Ordinal);
            foreach (var (port, binding) in f.Returns)
            {
                if (!Identifier(port))
                    throw new InvalidDataException($"{path}: invalid return port '{port}'.");
                int? value = Lookup(locals, binding, path);
                ports.Add(port, enabled ? value : null);
                success &= value.HasValue;
            }
            active.Remove(name);
            visited.Add(name);
            return (ports, enabled && success);
        }

        private static int? Lookup(Dictionary<string, int?> locals, string key, string path) =>
            key is not null && locals.TryGetValue(key, out var value) ? value :
                throw new InvalidDataException($"{path}: unknown binding '{key}'.");

        private bool Block(Step[] steps, string path, Dictionary<string, int?> locals,
            HashSet<string> names, bool enabled, bool serial)
        {
            bool success = true;
            foreach (var step in steps)
            {
                if (step is null || !Identifier(step.Id) || !names.Add(step.Id))
                    throw new InvalidDataException($"{path}: invalid or duplicate step '{step?.Id}'.");
                string id = $"{path}/{step.Id}";
                CheckShape(step, step.Args?.Length ?? 0, id);
                bool allowed = enabled && (!serial || success);
                if (step.Op is "if" or "choose")
                {
                    // An unlabelled choice binds a result but adds no arm path component.
                    string armPath = step.Op == "choose" ? path : id;
                    success &= Branch(step, id, armPath, locals, names, allowed);
                    continue;
                }

                var args = (step.Args ?? []).Select(key => Lookup(locals, key, id)).ToArray();

                // Keep walking disabled scopes to validate bindings and fault IDs.
                // Only enabled primitives with all operands present can make an attempt.
                switch (step.Op)
                {
                    case "call":
                        var (ports, completed) = Invoke(step.Function!, args, id, allowed);
                        foreach (var (port, value) in ports)
                            locals.Add($"{step.Id}.{port}", value);
                        success &= completed;
                        break;

                    case "par" or "serial":
                        success &= Block(step.Body!, id, locals, names, allowed, step.Op == "serial");
                        break;

                    default:
                        bool injected = (step.Op is "read" or "write" or "opaque") && remaining.Remove(id);
                        int? result = allowed && args.All(a => a.HasValue)
                            ? Primitive(step, id, args, injected) : null;
                        locals.Add(step.Id, result);
                        success &= result.HasValue;
                        break;
                }
            }
            return success;
        }

        private bool Branch(Step step, string id, string armPath, Dictionary<string, int?> locals,
            HashSet<string> names, bool allowed)
        {
            var refs = step.Args!;
            int? condition = Lookup(locals, refs[0], id);
            bool takeThen = allowed && condition is not null and not 0;
            bool takeElse = allowed && condition == 0;

            // Walk both arms for validation. Only the selected arm can perform effects.
            var thenLocals = new Dictionary<string, int?>(locals);
            var elseLocals = new Dictionary<string, int?>(locals);
            bool thenOk = Block(step.Body!, armPath, thenLocals, names, takeThen, false);
            bool elseOk = Block(step.Else ?? [], armPath, elseLocals, names, takeElse, false);
            bool completed = (takeThen && thenOk) || (takeElse && elseOk);
            if (step.Op == "if")
                return completed;

            // An available result can escape even if unrelated selected work failed.
            // Only strict successors require both the value and full arm completion.
            int? thenValue = Lookup(thenLocals, refs[1], $"{id} (then result)");
            int? elseValue = Lookup(elseLocals, refs[2], $"{id} (else result)");
            int? result = takeThen ? thenValue : takeElse ? elseValue : null;
            locals.Add(step.Id, result);
            return completed && result.HasValue;
        }

        private int? Primitive(Step step, string id, int?[] args, bool injected)
        {
            switch (step.Op)
            {
                case "const": return step.Value;
                case "copy": return args[0];
                case "add": return unchecked(args[0] + args[1]);
                case "sub": return unchecked(args[0] - args[1]);
                case "mul": return unchecked(args[0] * args[1]);
                case "div":
                case "mod":
                    if (args[1] == 0)
                        return Fail(id, "division by zero");
                    // Widen first so even MinValue / -1 has a representable quotient.
                    long dividend = args[0]!.Value;
                    int divisor = args[1]!.Value;
                    return unchecked((int)(step.Op == "div" ? dividend / divisor : dividend % divisor));
                case "less": return args[0] < args[1] ? 1 : 0;
                case "check": return args[0] == 0 ? Fail(id, "validation") : args[0];
                case "fail": return Fail(id, "explicit");
            }

            string resource = step.Resource ?? "*";
            if (injected)
            {
                effects.Add(new(id, resource, step.Op, null, "injected"));
                return Fail(id, "injected");
            }

            int result = step.Op == "read" ? world.GetValueOrDefault(resource) : args[0]!.Value;
            if (step.Op == "write")
                world[resource] = result;
            effects.Add(new(id, resource, step.Op, result, null));
            return result;
        }

        private int? Fail(string id, string error)
        {
            failures.Add(new(id, error));
            return null;
        }
    }

    private static void CheckShape(Step step, int count, string id)
    {
        int arity = step.Op switch
        {
            "const" or "fail" or "read" or "serial" or "par" => 0,
            "check" or "write" or "opaque" or "if" or "copy" => 1,
            "add" or "sub" or "mul" or "div" or "mod" or "less" => 2,
            "choose" => 3,
            "call" => count, // checked against the callee on entry
            _ => throw new InvalidDataException($"{id}: unknown operation '{step.Op}'.")
        };
        if (count != arity)
            throw new InvalidDataException($"{id}: '{step.Op}' expects {arity} arguments.");
        if ((step.Op == "const") != step.Value.HasValue ||
            (step.Op == "call") != (step.Function is not null) ||
            (step.Op is "if" or "choose" or "serial" or "par") != (step.Body is not null) ||
            (step.Op == "choose" && step.Else is null) ||
            (step.Op is not ("if" or "choose") && step.Else is not null) ||
            (step.Op is "read" or "write" ? !Identifier(step.Resource) : step.Resource is not null))
            throw new InvalidDataException($"{id}: invalid fields for '{step.Op}'.");
    }

    // Stable within a resource, with opaque attempts (including failures) fixed in place.
    private static Event[] Normalize(List<Event> effects)
    {
        var ordered = new List<Event>(effects.Count);
        var run = new List<Event>();
        foreach (var effect in effects)
        {
            if (effect.Op == "opaque")
            {
                ordered.AddRange(run.OrderBy(e => e.Resource, StringComparer.Ordinal));
                run.Clear();
                ordered.Add(effect);
            }
            else
                run.Add(effect);
        }
        ordered.AddRange(run.OrderBy(e => e.Resource, StringComparer.Ordinal));
        return ordered.ToArray();
    }
}
