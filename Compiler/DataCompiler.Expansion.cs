// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private readonly record struct Cost(int Nodes, int Bindings, int Depth, int GuardDepth, int? ForwardedParameter,
        int ConstantBytes = 0);

    private sealed partial class Analysis
    {
        private bool usesSerialCallResults;

        // Untrusted chains can be thousands of functions deep. Check every
        // definition iteratively and charge cached costs once per call site.
        private void CheckExpansion(List<Definition> definitions)
        {
            var stack = new Stack<(Definition Function, int Next)>();
            foreach (var root in definitions)
            {
                if (root.Visited) continue;
                stack.Push((root, 0));
                while (stack.TryPop(out var frame))
                {
                    var (fn, next) = frame;
                    fn.Active = true;
                    if (next == fn.Steps.Count)
                    {
                        if (!unified) fn.Size = Measure(fn);
                        else
                        {
                            // Serial demand belongs to the caller. A pinned function
                            // keeps the expansion policy of its original source.
                            bool byResult = !OriginalLayout && !(fn.LexicalOwner ?? fn).Syntax.LegacySerialCalls;
                            foreach (var item in fn.Steps)
                            {
                                if (byResult && item.Context.Required && item.Target != null)
                                {
                                    fn.SerialCallResults = true;
                                    usesSerialCallResults = true;
                                }
                                if (item.Callee?.Barrier != null) fn.Barrier ??= item.Span;
                                if (item.Callee is { } callee && effectful.Contains(callee))
                                {
                                    effectful.Add(fn);
                                    if (includesRead.Contains(callee)) includesRead.Add(fn);
                                    if (includesOrdered.Contains(callee)) includesOrdered.Add(fn);
                                }
                            }
                            if (fn.TailCall is { } tail && (effectful.Contains(fn) || fn.Barrier != null))
                                Error("MS5110", tail, "A bounded tail call must be pure and independent of serial operations.");
                            dependencyOrder.Add(fn);
                        }
                        fn.Active = false;
                        fn.Visited = true;
                        continue;
                    }

                    stack.Push((fn, next + 1));
                    var step = fn.Steps[next];
                    if (step.Callee is not { } child || child.Visited) continue;
                    if (child.Active)
                        Error("MS5110", new(step.Span.Start, Math.Min(step.Span.Length, step.Op.Length)), $"Recursive call to '{step.Op}'.");
                    else stack.Push((child, 0));
                }
            }
        }

        private Cost? Measure(Definition fn)
        {
            int bindings = fn.Bindings;
            if (bindings > MaxBindings)
            {
                Error("MS5112", fn.Syntax.Name.Span, $"Data expansion exceeds {MaxBindings} bindings.");
                return null;
            }

            int count = 0, depth = 0, guardDepth = 0, constantBytes = 0;
            foreach (var step in fn.Steps)
            {
                // A retained definition pays once. A scalar helper is inlined
                // into each caller, including branches which may never run.
                int added = step.Bytes != null ? step.Bytes.Length :
                    step.Text != null ? System.Text.Encoding.UTF8.GetByteCount(step.Text) :
                    retainedCalls && fn.Syntax.ConstantKeyword == null ? 0 : step.Target?.Size?.ConstantBytes ?? 0;
                constantBytes += added;
                if (constantBytes > TextConstants.MaxBodyBytes)
                {
                    Error("GV2024", step.Span, $"Literal adds {added} bytes, bringing this body to {constantBytes} of {TextConstants.MaxBodyBytes} allowed bytes.");
                    return null;
                }
                if (retainedCalls && fn.Syntax.ConstantKeyword != null && step.Target is { } dependency &&
                    (dependency.Syntax.ConstantKeyword == null || dependency.Size == null))
                {
                    Error("GV2015", step.Span, "Package constants can only depend on local constants and scalar operations.");
                    return null;
                }
                if (retainedCalls && fn.Syntax.ConstantKeyword == null)
                {
                    // This backend keeps the call as a single activity. A serial
                    // callee still contributes its completion to the caller.
                    count++;
                    if (step.Callee?.Barrier != null) fn.Barrier ??= step.Span;
                }
                else if (step.Target == null) count++;
                else
                {
                    if (step.Target.Size is not { } child) return null;
                    count += child.Nodes;
                    bindings += child.Bindings;
                    depth = Math.Max(depth, child.Depth + 1);
                    if (step.Context.Required && child.ForwardedParameter != null) count++;
                    if (step.Target.Barrier != null) fn.Barrier ??= step.Span;
                }

                guardDepth = Math.Max(guardDepth, step.Context.Guards.AsSpan().Length +
                    (step.Target?.Size?.GuardDepth ?? 0));
                if (count > MaxSteps)
                    Error("MS5111", step.Span, $"Data expansion exceeds {MaxSteps} nodes.");
                else if (bindings > MaxBindings)
                    Error("MS5112", step.Span, $"Data expansion exceeds {MaxBindings} bindings.");
                else if (depth > MaxDepth)
                    Error("MS5113", step.Span, $"Data call depth exceeds {MaxDepth}.");
                else if (guardDepth > MaxDepth + 1)
                    Error("MS5113", step.Span, $"Data guard depth exceeds {MaxDepth + 1}.");
                else continue;
                return null;
            }

            if (!fn.IsStep && fn.Barrier is { } barrier)
            {
                if (++count > MaxSteps)
                {
                    Error("MS5111", barrier, $"Data expansion exceeds {MaxSteps} nodes.");
                    return null;
                }
                return new(count, bindings, depth, guardDepth, null, constantBytes);
            }
            return new(count, bindings, depth, guardDepth, ForwardedParameter(fn), constantBytes);
        }

        // A helper can forward a caller's parameter through several identity
        // calls, or return a value produced inside its own sibling interval.
        // Only the first case needs a serial Copy. Follow earlier slots only:
        // unresolved names and invalid arities can leave holes during checking.
        private static int? ForwardedParameter(Definition fn)
        {
            int slot = fn.Output;
            while (slot >= fn.Parameters.Length)
            {
                int index = slot - fn.Parameters.Length;
                if (index >= fn.Steps.Count) return null;
                var step = fn.Steps[index];
                if (step.Target?.Size?.ForwardedParameter is not { } parameter ||
                    parameter >= step.Inputs.Length || step.Inputs[parameter] >= slot)
                    return null;
                slot = step.Inputs[parameter];
            }
            return slot;
        }
    }

    // Only bounded, well-typed functions reach this pass. Each local instruction
    // expands to a contiguous interval, possibly empty for an identity helper.
    private static int Expand(Definition fn, int[] parameters, ImmutableArray<DataNode>.Builder nodes,
        ImmutableArray<int> incoming, ImmutableArray<int> guards, ImmutableArray<TextSpan> callers)
    {
        var slots = new int[parameters.Length + fn.Steps.Count];
        parameters.CopyTo(slots, 0);
        var boundaries = new int[fn.Steps.Count + 1];
        boundaries[0] = nodes.Count;
        var required = ImmutableArray.CreateBuilder<int>();
        for (int i = 0; i < fn.Steps.Count; i++)
        {
            var step = fn.Steps[i];
            var scope = step.Context;
            var after = incoming;
            if (scope.Start != scope.End)
            {
                var predecessors = ImmutableArray.CreateBuilder<int>();
                for (int j = scope.Start; j < scope.End; j++)
                    if (fn.Steps[j].PrivateUntil == 0 || i < fn.Steps[j].PrivateUntil)
                        Complete(j, predecessors);
                after = predecessors.ToImmutable();
            }

            var tests = guards;
            foreach (int guard in scope.Guards.AsSpan())
            {
                int predicate = slots[Math.Abs(guard) - 1];
                tests = tests.Add(guard > 0 ? predicate : -predicate);
            }

            int[] inputs = Array.ConvertAll(step.Inputs, local => slots[local]);
            int result;
            if (step.Target is { } helper)
            {
                result = Expand(helper, inputs, nodes, after, tests, callers.Add(step.Span));
                if (scope.Required && helper.Size!.Value.ForwardedParameter != null)
                {
                    // Even a zero-work call is a serial sibling. Preserve both
                    // its inherited gate and the successful value it forwards.
                    nodes.Add(new(nodes.Count + 1, "Copy", helper.Result!.Value, [result], step.Span)
                        { After = after, Guards = tests, CallSites = callers });
                    result = nodes.Count;
                }
                if (!scope.Required && step.PrivateUntil == 0 && helper.Barrier != null) required.Add(result);
            }
            else
            {
                nodes.Add(new(nodes.Count + 1, step.Op, step.Kind!.Value, [.. inputs], step.Span)
                {
                    After = after, Guards = tests, CallSites = callers,
                    Literal = step.Literal, Resource = step.Resource, Text = step.Text, Bytes = step.Bytes
                });
                result = nodes.Count;
                if (!scope.Required && step.PrivateUntil == 0 && step.IterationBody?.Barrier != null)
                    required.Add(result);
            }
            slots[parameters.Length + i] = result;
            boundaries[i + 1] = nodes.Count;
            if (scope.Required && step.PrivateUntil == 0)
                Complete(i, required);
        }

        int output = slots[fn.Output];
        if (fn.Barrier is not { } span) return output;
        if (fn.IsStep)
        {
            nodes[output - 1] = nodes[output - 1] with { After = required.ToImmutable() };
            return output;
        }
        // A serial function retains every required sibling, including guarded work.
        nodes.Add(new(nodes.Count + 1, "Copy", fn.Result!.Value, [output], span)
        {
            After = required.Count == 0 ? incoming : required.ToImmutable(),
            Guards = guards, CallSites = callers
        });
        return nodes.Count;

        // An inlined call is one sibling. Its result already carries the
        // callee's own completion barrier. Waiting separately on the entire
        // interval would rethrow caught errors and force private fields.
        // Argument expressions still belong to the caller, each with its
        // own step. A forwarding helper has the explicit Copy above.
        void Complete(int index, ImmutableArray<int>.Builder destination)
        {
            var step = fn.Steps[index];
            if (fn.SerialCallResults && step.Context.Required && step.Target != null)
                destination.Add(slots[parameters.Length + index]);
            else
                for (int id = boundaries[index] + 1; id <= boundaries[index + 1]; id++) destination.Add(id);
        }
    }
}
