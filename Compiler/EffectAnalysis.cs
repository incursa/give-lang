// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace Monad.Compiler;

/// <summary>
/// Conservative effects of one function, including its callees and both arms of every branch.
/// Serial records only the function's own declaration. MayRead and MayWrite list known names
/// in ordinal order. Opaque means either set may extend to any resource.
/// MayFail covers possible primitive failures, including injected faults, independently of
/// whether any particular output becomes available.
/// </summary>
public sealed record FunctionEffectSummary(string Function, bool Serial,
    ImmutableArray<string> MayRead, ImmutableArray<string> MayWrite, bool Opaque, bool MayFail);

/// <summary>Descriptive source facts. These do not grant permission to run or reorder steps.</summary>
public static class EffectAnalysis
{
    /// <summary>
    /// Supply a successfully bound or validated Source, unchanged during analysis.
    /// Both language profiles use the same operations here. This is not a substitute for
    /// binding, checking argument shapes or enforcing expansion budgets. Results include
    /// unused definitions, ordered by ordinal function name. No occurrences are expanded.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// An unrecognized operation, unresolved call, cycle or incomplete effect description was found.
    /// </exception>
    public static ImmutableArray<FunctionEffectSummary> Analyze(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var definitions = new Dictionary<string, Effects>(StringComparer.Ordinal);
        foreach (var function in source.Functions ?? throw new InvalidDataException("Missing functions."))
        {
            if (function is null || string.IsNullOrEmpty(function.Name) || function.Body is null)
                throw new InvalidDataException("Incomplete function definition.");
            if (!definitions.TryAdd(function.Name, new Effects(function)))
                throw new InvalidDataException($"Duplicate function '{function.Name}'.");
        }

        // A caller needs a callee's facts only once, even for repeated calls or diamonds.
        var ready = new Queue<Effects>();
        foreach (var effects in definitions.Values)
        {
            effects.Scan(definitions);
            if (effects.Pending.Count == 0) ready.Enqueue(effects);
        }

        int completed = 0;
        while (ready.TryDequeue(out var callee))
        {
            completed++;
            foreach (var caller in callee.Callers)
            {
                caller.Include(callee);
                caller.Pending.Remove(callee);
                if (caller.Pending.Count == 0) ready.Enqueue(caller);
            }
        }
        if (completed != definitions.Count)
            throw new InvalidDataException("Cannot summarize a recursive call graph.");

        return [.. definitions.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value.Freeze())];
    }

    private sealed class Effects(Function function)
    {
        public HashSet<Effects> Pending { get; } = [];
        public List<Effects> Callers { get; } = [];
        private readonly HashSet<string> reads = new(StringComparer.Ordinal);
        private readonly HashSet<string> writes = new(StringComparer.Ordinal);
        private bool opaque;
        private bool mayFail;

        public void Include(Effects callee)
        {
            reads.UnionWith(callee.reads);
            writes.UnionWith(callee.writes);
            opaque |= callee.opaque;
            mayFail |= callee.mayFail;
        }

        public FunctionEffectSummary Freeze() => new(function.Name, function.Serial,
            [.. reads.Order(StringComparer.Ordinal)], [.. writes.Order(StringComparer.Ordinal)], opaque, mayFail);

        public void Scan(Dictionary<string, Effects> definitions)
        {
            foreach (var step in Steps(function.Body))
            {
                switch (step.Op)
                {
                    case "const" or "less" or "add" or "sub" or "mul" or "copy" or "serial" or "par" or "if" or "choose":
                        break;
                    case "fail" or "check" or "div" or "mod":
                        mayFail = true;
                        break;
                    case "read" or "write":
                        if (string.IsNullOrEmpty(step.Resource))
                            throw new InvalidDataException($"Missing resource for '{step.Id}'.");
                        (step.Op == "read" ? reads : writes).Add(step.Resource);
                        mayFail = true;
                        break;
                    case "opaque":
                        opaque = mayFail = true;
                        break;
                    case "call":
                        if (step.Function is null || !definitions.TryGetValue(step.Function, out var callee))
                            throw new InvalidDataException($"Unknown function '{step.Function}'.");
                        if (Pending.Add(callee)) callee.Callers.Add(this);
                        break;
                    default:
                        throw new InvalidDataException($"Unknown operation '{step.Op}' in '{function.Name}'.");
                }
            }
        }
    }

    // Bound source can precede lowering's depth checks. Avoid using the CLR call stack,
    // and guard against cycles in mutable DTO arrays supplied by library callers.
    private static IEnumerable<Step> Steps(Step[] body)
    {
        var stack = new Stack<(Step[] Body, bool Exit)>();
        // An array is active until its exit frame, then its effects are already counted.
        var visited = new Dictionary<Step[], bool>();
        stack.Push((body, false));
        while (stack.TryPop(out var frame))
        {
            if (frame.Exit)
            {
                visited[frame.Body] = true;
                continue;
            }
            if (!visited.TryAdd(frame.Body, false))
            {
                if (!visited[frame.Body]) throw new InvalidDataException("Cyclic step body.");
                continue;
            }
            stack.Push((frame.Body, true));
            foreach (var step in frame.Body)
            {
                if (step is null) throw new InvalidDataException("Missing step.");
                if (step.Op is "serial" or "par" or "if" or "choose")
                {
                    stack.Push((step.Body ?? throw new InvalidDataException($"Missing body for '{step.Id}'."), false));
                    if (step.Else is not null) stack.Push((step.Else, false));
                }
                yield return step;
            }
        }
    }
}
