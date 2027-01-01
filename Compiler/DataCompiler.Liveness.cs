// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        // Imports carry their source contract, including effects, even before a
        // deployment chooses its roots. A host read remains demand-driven.
        internal readonly HashSet<Definition> effectful = [];
        private readonly List<Definition> dependencyOrder = [];

        // Instructions are topological. A single backwards pass includes all
        // value inputs, signed guards and visible serial predecessors. A private
        // recovery operand is never promoted to a completion root.
        // Capture projection can premark source instructions as roots. Only
        // the final pass adjusts binding cost after all dependencies are known.
        private void Compact(Definition fn, bool[]? roots = null)
        {
            var steps = fn.Steps;
            int n = fn.Parameters.Length;
            var live = roots ?? new bool[n + steps.Count];
            live[fn.Output] = true;
            for (int i = steps.Count - 1; i >= 0; --i)
            {
                var step = steps[i];
                var scope = step.Context;
                if (step.PrivateUntil == 0 && (scope.Required || step.Callee?.Barrier != null) ||
                    step.Callee is { } callee && effectful.Contains(callee))
                    live[n + i] = true;
                if (!live[n + i]) continue;
                foreach (int slot in step.Inputs) live[slot] = true;
                foreach (int guard in scope.Guards.AsSpan()) live[Math.Abs(guard) - 1] = true;
                for (int j = scope.Start; j < scope.End; ++j)
                    if (steps[j].PrivateUntil == 0 || i < steps[j].PrivateUntil)
                        live[n + j] = true;
            }

            // Aliases consume binder memory but no expansion work. Retain
            // a cost for each call frame, including zero-step forwarders.
            if (roots == null)
                fn.Bindings = Math.Min(fn.Bindings, n + 1 + live.AsSpan(n).Count(true));
            if (!live.AsSpan(n).Contains(false)) return;
            // Prefix counts map both slot numbers and half-open boundaries.
            var before = new int[steps.Count + 1];
            for (int i = 0; i < steps.Count; ++i)
                before[i + 1] = before[i] + (live[n + i] ? 1 : 0);
            int Slot(int slot) => slot < n ? slot : n + before[slot - n];
            int Guard(int g) => Math.Sign(g) * (Slot(Math.Abs(g) - 1) + 1);
            for (int i = 0; i < steps.Count; ++i)
            {
                if (!live[n + i]) continue;
                var step = steps[i];
                var c = step.Context;
                steps[before[i]] = step with
                {
                    Inputs = Array.ConvertAll(step.Inputs, Slot),
                    PrivateUntil = before[step.PrivateUntil],
                    Context = new(before[c.Start], before[c.End],
                        c.Guards.IsDefault ? default : [.. c.Guards.Select(Guard)], c.Required)
                };
            }
            steps.RemoveRange(before[^1], steps.Count - before[^1]);
            fn.Output = Slot(fn.Output);
        }

        private HashSet<Definition> Closure(IEnumerable<Definition> roots, bool includeDeclarations = false)
        {
            var local = includeDeclarations ? lambdaBodies.ToLookup(f => f.LexicalOwner) : null;
            var seen = new HashSet<Definition>();
            var pending = new Stack<Definition>(roots);
            while (pending.TryPop(out var fn))
            {
                if (!seen.Add(fn)) continue;
                if (local != null) foreach (var child in local[fn]) pending.Push(child);
                foreach (var step in fn.Steps)
                {
                    if (step.Callee is { } callee) pending.Push(callee);
                    else if (step.Resource is { } name &&
                        (step.Op is "Fold" or "FoldBytes" ||
                         Builtins.TryGetValue(step.Op, out var builtin) && builtin.Last == Operand.Function) &&
                        functions.TryGetValue(name, out var target))
                        pending.Push(target);
                }
            }
            return seen;
        }

        // All declarations have been bound and checked for cycles. Evaluate
        // constants even when private. Their initializer dependencies must
        // satisfy constant restrictions before any dead work is removed.
        private bool OriginalLayout => replay || textMode == GiveTextMode.LegacyExpansion;

        private void PrepareGive()
        {
            if (OriginalLayout)
            {
                // Keep the historical limits and slot numbering for v1–v5
                // bundles, including bodies that are never called.
                foreach (var fn in dependencyOrder)
                {
                    fn.Size = Measure(fn);
                    if (errors.Count != 0) return;
                    if (fn.Syntax.ConstantKeyword != null) ResolveConstant(fn, false);
                    if (errors.Count != 0) return;
                }
                return;
            }
            if (tables != null)
            {
                CheckPageSources();
                if (errors.Count != 0) return;
            }
            if (collections != null)
            {
                CheckCollectionDependencies();
                if (errors.Count != 0) return;
            }
            var initializers = Closure(dependencyOrder.Where(f => f.Syntax.ConstantKeyword != null));
            var checkedBodies = new HashSet<Definition>();
            foreach (var fn in dependencyOrder)
            {
                RememberCalls(fn);
                // Validate each source occurrence even if it will disappear.
                // Expanded literals pay separately in the chosen scalar body.
                int bytes = 0;
                foreach (var step in fn.Steps)
                {
                    if (step.Text is not { } text) continue;
                    int added = Encoding.UTF8.GetByteCount(text);
                    if ((bytes += added) <= TextConstants.MaxBodyBytes) continue;
                    Error("GV2024", step.Span, $"Text adds {added} UTF-8 bytes, bringing this body to {bytes} of {TextConstants.MaxBodyBytes} allowed bytes.");
                    return;
                }
                if (!initializers.Contains(fn)) continue;
                // Keep the original spelling, slot order and reader selection for
                // pre-existing closed scalar arithmetic. Other closed initializers
                // use retained code and can have an arbitrarily larger call tree.
                bool needsCheck = fn.Result == TextKind.Record || fn.Barrier != null || fn.Steps.Any(step =>
                    step.Kind is TextKind.Record or TextKind.Lines || step.FoldStep != null || Iteration.IsOperation(step.Op) ||
                    Monad.Computation.ColumnOperation.TryParse(step.Op, out _, out _) ||
                    step.Op is "Require" or "Recover" or "ValueOrDefault" or "FailureCode" or "OptionalValue" ||
                    step.Target is { } callee &&
                        (checkedBodies.Contains(callee) || retainedCalls && callee.Syntax.ConstantKeyword == null ||
                            buildExternal?.ContainsKey(callee) == true));
                if (!needsCheck)
                {
                    // A size report for an unused build helper is not a limit
                    // on the computation it can perform at build time.
                    int before = errors.Count;
                    fn.Size = Measure(fn);
                    if (fn.Size == null && errors.Count > before &&
                        errors.Skip(before).All(d => d.Code is "MS5111" or "MS5112" or "MS5113" or "GV2024"))
                    {
                        errors.RemoveRange(before, errors.Count - before);
                        needsCheck = true;
                    }
                    if (errors.Count != 0) return;
                }
                if (fn.Syntax.ConstantKeyword == null)
                {
                    if (needsCheck) checkedBodies.Add(fn);
                }
                else if (!IsTable(fn)) ResolveConstant(fn, needsCheck);
                if (errors.Count != 0) return;
            }
            foreach (var fn in dependencyOrder) Compact(fn);
            if (UsesBuildEvaluation) OrderGeneratedBodies(initializers);
        }

        // A validator on incoming data is a root even when main ignores it.
        private HashSet<Definition> EntryClosure(Definition main)
        {
            var roots = new List<Definition> { main };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Input(string name)
            {
                if (!seen.Add(name)) return;
                roots.AddRange(validators[name]);
                foreach (var field in boundFields[name])
                    if (field.Product is { } child) Input(child);
            }
            for (int i = 0; i < main.Parameters.Length; i++)
                if (main.ParameterProduct(i) is { } product) Input(product);
            return Closure(roots);
        }

        private void SizeEntry(Definition main)
        {
            if (OriginalLayout) return;
            var selected = EntryClosure(main);
            // A scalar call aliases parameters to caller slots. For wide calls
            // avoid expanding producers used only by unread parameters. Keep
            // the signature intact and let Compact preserve required effects,
            // guards and serial predecessors even on discarded operands.
            var unused = new Dictionary<Definition, int[]>();
            foreach (var fn in dependencyOrder)
            {
                if (!selected.Contains(fn)) continue;
                bool changed = false;
                for (int i = 0; i < fn.Steps.Count; i++)
                {
                    var call = fn.Steps[i];
                    if (call.Target == null || !unused.TryGetValue(call.Target, out var aliases)) continue;
                    fn.Steps[i] = call with { Inputs = Array.ConvertAll(aliases, j => call.Inputs[j]) };
                    changed = true;
                }
                if (changed) Compact(fn);
                if (fn.Parameters.Length < MaxSteps || fn.Barrier != null || effectful.Contains(fn) ||
                    fn.Parameters.Contains(TextKind.Record)) continue;
                var used = new HashSet<int> { fn.Output };
                foreach (var instruction in fn.Steps)
                {
                    used.UnionWith(instruction.Inputs);
                    foreach (int guard in instruction.Context.Guards.AsSpan()) used.Add(Math.Abs(guard) - 1);
                }
                var slots = Enumerable.Range(0, fn.Parameters.Length).ToArray();
                var first = slots.Where(used.Contains).GroupBy(j => fn.Parameters[j]!.Value)
                    .ToDictionary(g => g.Key, g => g.First());
                for (int j = 0; j < slots.Length; j++)
                    if (!used.Contains(j)) slots[j] = first.GetValueOrDefault(fn.Parameters[j]!.Value, j);
                // Count the distinct parameter aliases paid by expansion.
                fn.Bindings -= slots.Length - slots.Distinct().Count();
                unused.Add(fn, slots);
            }
            foreach (var fn in dependencyOrder)
                if (selected.Contains(fn))
                {
                    fn.Size = Measure(fn);
                    if (fn.IsStep && fn.Size is { } size && size.Nodes > MaxSteps - fn.Parameters.Length)
                        Error("MS5111", fn.Syntax.Name.Span, "The step needs a retained entry frame.");
                }
        }
    }
}
