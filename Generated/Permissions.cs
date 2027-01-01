// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad;

public static partial class GeneratedChecks
{
    private sealed record Issue(string Kind, string Target);

    // A source binding carries the transition by which its value could be used.
    // Zero means permission at entry, -1 means permission was never granted.
    private readonly record struct Binding(int? Value, int Ready);
    private static int Both(int a, int b) => a < 0 || b < 0 ? -1 : Math.Max(a, b);

    // Use observed primitive outcomes as evidence, never lowered dependencies,
    // synthetic copies or the reference evaluator's notion of call success.
    private sealed class Permissions(Source source, Run run)
    {
        private readonly Dictionary<string, (Frame Frame, int Time)> frames = run.Trace
            .Select((f, i) => (Frame: f, Time: i + 1)).ToDictionary(p => p.Frame.Id);
        private Issue? issue;

        public Issue? Check()
        {
            var (exports, _) = Call("main", "main", [], 0);
            foreach (var (name, binding) in exports)
            {
                bool present = run.Observation.Values.ContainsKey(name);
                if (present != (binding.Ready >= 0))
                    issue ??= new(present ? "unauthorized-port" : "missing-port", name);
            }
            return issue;
        }

        private (Dictionary<string, Binding> Exports, int Done) Call(
            string name, string path, Binding[] args, int enabled)
        {
            var function = source.Functions.Single(f => f.Name == name);
            var locals = new Dictionary<string, Binding>();
            for (int i = 0; i < args.Length; i++)
                locals.Add(function.Parameters[i], args[i]);
            int done = Block(function.Body, path, locals, enabled, false);
            var exports = new Dictionary<string, Binding>();
            foreach (var (port, reference) in function.Returns)
            {
                var result = locals[reference];
                // Even a forwarded parameter requires this call's permission.
                int ready = Both(enabled, result.Ready);
                exports.Add(port, result with { Ready = ready });
                done = Both(done, ready);
            }
            return (exports, done);
        }

        private int Block(Step[] steps, string path, Dictionary<string, Binding> locals, int enabled, bool serial)
        {
            int done = enabled;
            foreach (var step in steps)
            {
                string id = $"{path}/{step.Id}";
                int start = serial ? done : enabled;
                Binding[] args = step.Args?.Select(a => locals[a]).ToArray() ?? [];
                int finish;
                switch (step.Op)
                {
                    case "call":
                        var (exports, completed) = Call(step.Function!, id, args, start);
                        foreach (var (port, export) in exports)
                            locals.Add($"{step.Id}.{port}", export);
                        finish = completed;
                        break;
                    case "serial" or "par":
                        finish = Block(step.Body!, id, locals, start, step.Op == "serial");
                        break;
                    case "if":
                        int selected = Both(start, args[0].Ready);
                        bool take = args[0].Value != 0;
                        int left = Block(step.Body!, id, new(locals), take ? selected : -1, false);
                        int right = Block(step.Else ?? [], id, new(locals), take ? -1 : selected, false);
                        finish = take ? left : right;
                        break;
                    default:
                        foreach (var arg in args) start = Both(start, arg.Ready);
                        var binding = Primitive(step, id, start);
                        locals.Add(step.Id, binding);
                        finish = binding.Ready;
                        break;
                }
                done = Both(done, finish);
            }
            return done;
        }

        private Binding Primitive(Step step, string id, int start)
        {
            if (!frames.TryGetValue(id, out var item))
            {
                issue ??= new("missing-transition", id);
                return new(null, -1);
            }
            var (frame, time) = item;
            bool attempted = frame.State is "ok" or "failed";
            if (attempted != (start >= 0))
                issue ??= new(attempted ? "unauthorized-attempt" : "missing-attempt", id);
            if (attempted && time <= start)
                issue ??= new("premature-attempt", id);
            if (step.Op is "read" or "write" or "opaque" &&
                run.Observation.Effects.Count(e => e.Id == id) != (start >= 0 ? 1 : 0))
                issue ??= new("effect-count", id);
            return new(frame.Value, frame.State == "ok" && start >= 0 ? time : -1);
        }
    }

    private static Issue? Diagnose(Source source, Run run, Observation expected)
    {
        var permission = new Permissions(source, run).Check();
        bool equal = Compare.Equal(expected, run.Observation);
        if (permission != null || equal) return permission;

        // Keep the offending occurrence/key stable while shrinking a differential.
        var actual = run.Observation;
        foreach (var key in expected.Values.Keys.Union(actual.Values.Keys))
            if (!expected.Values.TryGetValue(key, out var x) || !actual.Values.TryGetValue(key, out var y) || x != y)
                return new("value", key);
        if (!expected.Effects.SequenceEqual(actual.Effects))
            return new("effect", Difference(expected.Effects, actual.Effects).Id);
        if (!expected.Failures.SequenceEqual(actual.Failures))
            return new("failure", Difference(expected.Failures, actual.Failures).Id);
        return new("world", expected.World.Keys.Union(actual.World.Keys).First(key =>
            !expected.World.TryGetValue(key, out var x) || !actual.World.TryGetValue(key, out var y) || x != y));

        static T Difference<T>(T[] a, T[] b) where T : class
        {
            int i = 0;
            while (i < a.Length && i < b.Length && a[i].Equals(b[i])) i++;
            return i < b.Length ? b[i] : a[i];
        }
    }
}
