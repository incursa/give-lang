// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        public bool UsesProjectedCaptures { get; private set; }

        // A field identity starts with a producer slot in this invocation.
        // Nested fields have verified offsets relative to their own parent.
        // Never identify a capture by a local's spelling or a source span.
        private sealed record CapturePath(int Source, TextKind Kind, string? Product,
            CapturePath? Parent = null, int Offset = 0, string Operation = "Field");

        // A private step can alias owned scalar cells. Bind with the real
        // record types first, then transport just field references across
        // that boundary. State and index/item are always the first two ports.
        private void ProjectCaptures(Definition step, Definition caller, List<int> args, Context scope, EmitValue emit)
        {
            if (errors.Count != 0) return;
            if (indexedRows.Remove(step, out var reads) && step.Parameters.Length + step.Steps.Count > MaxSteps)
                ForwardRowFields(step, reads);
            if (!step.Parameters.Skip(2).Contains(TextKind.Record)) return;
            UsesProjectedCaptures = true;
            var syntax = step.Syntax;
            int n = step.Parameters.Length;
            var roots = new Dictionary<int, CapturePath>();
            var paths = new Dictionary<int, CapturePath>();
            var whole = new HashSet<int>();
            var joined = new int[step.Steps.Count + 1];
            foreach (var op in step.Steps)
            {
                joined[op.Context.Start]++;
                joined[op.Context.End]--;
            }
            for (int i = 2; i < n; i++)
                if (step.Parameters[i] == TextKind.Record)
                    paths[i] = roots[i] = new(args[i], TextKind.Record, step.ParameterProduct(i));

            // A plain chain needs one leaf. A real record argument (including
            // an outer closure's implicit argument) needs its original shape.
            // Rebuild that shape from lazy inputs, without running validators
            // again, changing a callee or weakening a strict receiver.
            for (int i = 0; i < step.Steps.Count; i++)
            {
                var op = step.Steps[i];
                if (i > 0) joined[i] += joined[i - 1];
                if (op.Target == null && op.Op is "Field" or "ResultPayload" &&
                    paths.TryGetValue(op.Inputs[0], out var parent))
                {
                    paths[n + i] = new(parent.Source, op.Kind!.Value, op.Resource, parent, op.Literal!.Value, op.Op);
                    if (op.Kind == TextKind.Record && (joined[i] != 0 || op.Context.Required ||
                        op.Context.Start != op.Context.End))
                        whole.Add(parent.Source);
                }
                else foreach (int id in op.Inputs)
                    if (paths.TryGetValue(id, out var port) && port.Kind == TextKind.Record) whole.Add(port.Source);
            }

            var names = ImmutableArray.CreateBuilder<SyntaxToken>();
            var types = ImmutableArray.CreateBuilder<SyntaxToken>();
            var kinds = new List<TextKind?>();
            var inputs = new List<int>();
            var projections = new Dictionary<CapturePath, int>();
            var cells = new Dictionary<CapturePath, int>();
            var packing = new List<Instruction>();
            int start = caller.Steps.Count;
            int[] slots = new int[n + step.Steps.Count];
            for (int i = 0; i < n; i++)
            {
                if (roots.ContainsKey(i)) continue;
                slots[i] = inputs.Count;
                inputs.Add(args[i]);
                kinds.Add(step.Parameters[i]);
                types.Add(syntax.ParameterTypes[i]);
                names.Add(syntax.Parameters[i]);
            }

            foreach (var (i, port) in roots)
                if (whole.Contains(port.Source))
                {
                    if (!layouts.ContainsKey(port.Product!))
                    {
                        Error("GV2035", syntax.Parameters[i].Span,
                            "This loop needs a complete result or option. Select an owned field before passing it.");
                        return;
                    }
                    slots[i] = Pack(port, syntax.Parameters[i]);
                }
            for (int i = 0; i < step.Steps.Count; i++)
                if (paths.TryGetValue(n + i, out var field) && !whole.Contains(field.Source) && field.Kind != TextKind.Record)
                {
                    Leaf(field, step.Steps[i].Span);
                }

            // A projection is only a reference, even inside a serial region.
            // Exclude it from following siblings' completion intervals. Leave
            // the producer and all of its own obligations exactly as bound.
            int end = caller.Steps.Count;
            for (int i = start; i < end; i++)
                caller.Steps[i] = caller.Steps[i] with { PrivateUntil = end };
            args.Clear();
            args.AddRange(inputs);

            var body = new Definition(syntax with
            {
                Parameters = names.DrainToImmutable(), ParameterTypes = types.DrainToImmutable()
            }, step.Result, [.. kinds])
            {
                Step = step.Step, Loop = step.Loop, LexicalOwner = step.LexicalOwner,
                Barrier = step.Barrier, Bindings = step.Bindings - n + inputs.Count
            };
            foreach (var pack in packing) body.Steps.Add(pack with { Inputs = [.. pack.Inputs.Select(Final)] });
            var before = new int[step.Steps.Count + 1];
            for (int i = 0; i < step.Steps.Count; i++)
            {
                before[i] = body.Steps.Count;
                var op = step.Steps[i];
                if (paths.TryGetValue(n + i, out var path) && !whole.Contains(path.Source))
                {
                    if (path.Kind == TextKind.Record) continue;
                    // The demand stays in its original guarded frame.
                    op = op with { Op = "Copy", Inputs = [cells[path]], Literal = null, Resource = null };
                }
                else op = op with { Inputs = [.. op.Inputs.Select(Slot)] };
                slots[n + i] = inputs.Count + body.Steps.Count;
                body.Steps.Add(op);
            }
            before[^1] = body.Steps.Count;
            for (int i = packing.Count; i < body.Steps.Count; i++)
            {
                var op = body.Steps[i];
                var c = op.Context;
                body.Steps[i] = op with
                {
                    Context = new(before[c.Start], before[c.End],
                        c.Guards.IsDefault ? default : [.. c.Guards.Select(Guard)], c.Required),
                    PrivateUntil = op.PrivateUntil == 0 ? 0 : before[op.PrivateUntil]
                };
            }
            body.Output = Slot(step.Output);
            loopSteps[syntax.Name.Text] = body;

            int Guard(int g) => Math.Sign(g) * (Slot(Math.Abs(g) - 1) + 1);
            int Slot(int id) => Final(slots[id]);
            // Pack ids are relative to the end of the eventual argument list.
            int Final(int id) => id >= 0 ? id : inputs.Count + ~id;

            int Actual(CapturePath path, TextSpan span)
            {
                if (path.Parent == null) return path.Source;
                if (projections.TryGetValue(path, out int slot)) return slot;
                return projections[path] = emit(path.Operation, path.Kind, [Actual(path.Parent, span)], span,
                    new(Guards: scope.Guards), literal: path.Offset, resource: path.Product).Slot;
            }

            int Leaf(CapturePath path, TextSpan span)
            {
                if (cells.TryGetValue(path, out int slot)) return slot;
                cells.Add(path, slot = inputs.Count);
                inputs.Add(Actual(path, span));
                kinds.Add(path.Kind);
                types.Add(syntax.Name with { Text = Name(path.Kind) });
                names.Add(syntax.Name with { Text = "$field" + slot.ToString(CultureInfo.InvariantCulture) });
                return slot;
            }

            int Pack(CapturePath path, SyntaxToken source)
            {
                if (cells.TryGetValue(path, out int slot)) return slot;
                string name = path.Product!;
                var fields = boundFields[name];
                var parts = new int[fields.Length + Methods(records[name]).Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    var part = new CapturePath(path.Source, field.Kind!.Value, field.Product, path, field.Offset);
                    parts[i] = field.Product == null ? Leaf(part, source.Span) : Pack(part, source);
                }
                for (int i = fields.Length; i < parts.Length; i++)
                    parts[i] = Leaf(new(path.Source, TextKind.Int, null, path,
                        layouts[name].Width + i - fields.Length), source.Span);
                // A row used as a complete argument also carries its original
                // constructor gate. Pass it as a reference, like every leaf.
                Context construction = default;
                if (lengthRows.Contains(path.Product!))
                {
                    int port = inputs.Count;
                    inputs.Add(emit("RecordReady", TextKind.Int, [Actual(path, source.Span)],
                        source.Span, new(Guards: scope.Guards)).Slot);
                    kinds.Add(TextKind.Int);
                    types.Add(syntax.Name with { Text = "int" });
                    names.Add(syntax.Name with { Text = "$ready" + port.ToString(CultureInfo.InvariantCulture) });
                    construction = new(packing.Count, packing.Count + 1);
                    packing.Add(new("Copy", TextKind.Int, [port], source.Span, default, null, null, null));
                }
                slot = ~packing.Count;
                packing.Add(new("Record", TextKind.Record, parts, source.Span, construction,
                    null, null, path.Product));
                return cells[path] = slot;
            }
        }
    }
}
