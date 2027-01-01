// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Private table function 0 forces a captured value. A capture names
        // a compiled producer and its frame, never a host callback. Function
        // 1 completes a product when an explicit ordering edge requires it.
        private void Helpers()
        {
            Begin();
            Get(0); Host("target", "r", "i"); Tee(6); Number(0); code.Add(0x48);
            If(Ref); Get(0); Else();
            if (!standalone)
            {
                Get(0); Host("defer", "r", "i");
                If(Ref); Get(0); FunctionRef(Force); Host("resolve", "rf"); Else();
            }
            Get(0);
            CaptureFailure(() =>
            {
                Get(0); Host("owner", "r");
                if (standalone)
                {
                    Field(0, Capture, 2); Get(6); Host("demand", "rii");
                }
                else
                {
                    Get(6); Op(0x11); Leb(code, Signature("r", "r")); Op(0);
                }
            });
            Host("remember", "rr");
            if (!standalone) End();
            End();
            RethrowFailure();
            Finish();

            Begin();
            Get(0); Host("fields", "r", "i"); Set(7);
            code.AddRange([2, 0x40, 3, 0x40]);
            Get(6); Get(7); code.AddRange([0x4e, 0x0d, 1]);
            Get(0); Get(6); Host("read", "ri"); Call(Force); Call(Complete); Drop();
            Get(6); Number(1); code.AddRange([0x6a, 0x21, 6, 0x0c, 0]);
            End(); End();
            Get(0);
            Finish();
        }

        private void Slot(Plan plan, Activity a)
        {
            if (!SupportedScalar(a.Type) && a.Type != "view" &&
                !(scope != null && a.Type.StartsWith("state.", StringComparison.Ordinal)) &&
                !a.Type.StartsWith("record.", StringComparison.Ordinal) &&
                !a.Type.StartsWith("locals.", StringComparison.Ordinal) &&
                !a.Type.StartsWith("iteration.", StringComparison.Ordinal))
                throw Unsupported($"cannot lower type {a.Type} at slot {a.Id}");

            if (standalone)
            {
                // Demand checks the frame and forces arguments before
                // dispatching a missing cell to its compiled producer.
                if (a.Form == Form.Argument) Null();
                else Evaluate(plan, a);
                return;
            }

            Get(0); Number(a.Id); Host("read", "ri");
            if (a.Form == Form.Argument) { Call(Force); return; }
            Tee(1); code.AddRange([0xd1, 0x45]); // a non-null cell has settled
            If(); Get(1); code.Add(0x0f); End();
            Evaluate(plan, a);
            Set(1);
            Get(0); Number(a.Id); Get(1); Host("write", "rir", "");
            Get(1);
        }

        private void Evaluate(Plan plan, Activity a)
        {
            foreach (int guard in a.Guards)
            {
                Integer(Math.Abs(guard));
                if (guard > 0) code.Add(0x45);
                If();
                if (standalone) { Number(0); Op(0xfb, 28); } // settled skip
                else Null();
                Op(0x0f); End();
            }
            foreach (int prior in a.After)
            {
                Demand(prior);
                if (scope == null) Call(Complete);
                Drop();
            }

            Expression(plan, a);
        }

        private void Bind(int destination, int index, int source)
        {
            Get(destination); Number(index);
            Get(0); Number(source); Number(start + source - 1);
            Host("capture", "rii");
            Host("write", "rir", "");
        }

        private readonly Dictionary<string, int[]> fieldIndices = new(StringComparer.Ordinal);

        // A projection identifies a field by its first flattened leaf.
        // Lazy products have one cell per direct field, including children.
        // Cache by the complete port to preserve the declaring unit.
        private int FieldIndex(string port, int offset)
        {
            if (!fieldIndices.TryGetValue(port, out var indices))
            {
                var layout = RecordLayout.Ports(port).First().Layout;
                indices = new int[layout.Leaves.Length];
                Array.Fill(indices, -1);
                for (int i = 0; i < layout.Fields.Length; i++) indices[layout.Fields[i].Offset] = i;
                fieldIndices.Add(port, indices);
            }
            if ((uint)offset >= indices.Length || indices[offset] < 0)
                throw Unsupported($"invalid record field offset {offset}");
            return indices[offset];
        }

        private void Expression(Plan plan, Activity a)
        {
            var args = a.Inputs;
            if (a.Form == Form.Select)
            {
                Integer(args[0]); If(Ref); Demand(args[1]); Else(); Demand(args[2]); End();
            }
            else if (a.Name == "Require")
            {
                Integer(args[0]); code.Add(0x45); FailIf(4); Demand(args[1]);
            }
            else if (standalone && EntryRegistry.IsObservation(a.Name)) Observe(a);
            else if (standalone && a.Name.StartsWith("scalar.", StringComparison.Ordinal))
            {
                Get(0); Number(a.Id);
                if (args.IsEmpty) Null();
                else { Demand(args[0]); Call(Complete); }
                Host(a.Name, "rir");
            }
            else if (scope != null && a.Name is "Pack" or "PublishRecord") PublishFields(a);
            else if (scope != null && a.Name is "RecordError" or "RecoverRecord") Observe(a);
            else if (a.Name is "Record" or "BlockState")
            {
                Number(args.Length); Host("product", "i"); Set(2);
                for (int i = 0; i < args.Length; i++) Bind(2, i, args[i]);
                Get(2);
            }
            else if (a.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            {
                int index = int.Parse(a.Name.AsSpan(a.Name.IndexOf('.') + 1), CultureInfo.InvariantCulture);
                string port = plan.Steps[args[0] - 1].Activity.Type;
                Demand(args[0]);
                if (port.StartsWith("record.", StringComparison.Ordinal))
                {
                    if (scope != null) { ProjectLeaf(port, index); return; }
                    index = FieldIndex(port, index);
                }
                Number(index); Host("read", "ri"); Call(Force);
            }
            else if (a.Name == "RecordReady")
            {
                Demand(args[0]); Drop(); Number(1); Box();
            }
            else if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            {
                string callee = a.Name[5..];
                Restore(a.Id, loop: false);
                ChildFrame(() =>
                {
                    Frame(callee); Set(2);
                    for (int i = 0; i < args.Length; i++) Bind(2, i + 1, args[i]);
                });
                Invoke(a.Id, callee, loop: false);
            }
            else if (ScalarPlan.FoldName(a.Name) is { } fold) Iterate(a, scope + fold, strict: true);
            else if (Iteration.StepName(a.Name) is { } name) Iterate(a, scope + name, strict: false);
            else if (a.Name is "IterationResult" or "BlockResult")
            {
                Demand(args[0]); Demand(args[1]); Host("next", "rr");
            }
            else Primitive(plan, a);
        }

        private void Frame(string name)
        {
            if (standalone) { Number(frameSizes[name]); Host("frame", "i"); }
            else Host("frame", "");
        }

        private void Iterate(Activity a, string step, bool strict)
        {
            var args = a.Inputs;
            bool textSource = a.Name.StartsWith("IterateText.", StringComparison.Ordinal);
            bool byteSource = a.Name.StartsWith(strict ? "FoldBytes." : "IterateBytes.", StringComparison.Ordinal);
            if (Iteration.IsRange(a.Name))
            {
                Integer(args[0]); Set(6);
                Integer(args[2]); Set(7);
            }
            else if (textSource || byteSource)
            {
                Demand(args[0]); Tee(4);
                Host(textSource ? "CodePointCount" : "ByteCount", "r"); Unbox(); Set(7);
            }
            else { Integer(args[0]); Set(7); }
            // A fold checks its bound before demanding even an empty seed.
            // Every carried field settles before the next visit.
            if (strict) { Get(7); Number(ScalarPlan.MaxIterations); code.Add(0x4b); FailIf(3); }
            Demand(args[1]);
            if (strict) Call(Complete);
            Set(3);
            Restore(a.Id, loop: true);

            code.AddRange([2, 0x40, 3, 0x40]);
            Get(6); Get(7); code.AddRange([0x4e, 0x0d, 1]); // signed index >= end
            ChildFrame(() =>
            {
                Frame(step); Set(2);
                Get(2); Number(1); Get(3); Host("write", "rir", "");
                Get(2); Number(2);
                if (textSource || byteSource)
                {
                    Get(4); Get(6); Box(); Host(textSource ? "CodePointAt" : "ByteAt", "rr");
                }
                else { Get(6); Box(); }
                Host("write", "rir", "");
                for (int i = 2; i < args.Length; i++) Bind(2, i + 1, args[i]);
            });
            Invoke(a.Id, step, loop: true, complete: strict);
            if (strict) Set(3);
            else
            {
                Set(5);
                Get(5); Number(1); Host("read", "ri"); Set(3);
                Get(5); Number(0); Host("read", "ri"); Unbox(); code.AddRange([0x0d, 1]);
            }
            Get(6); Number(1); code.AddRange([0x6a, 0x21, 6, 0x0c, 0]);
            End(); End();
            Get(3);
        }
    }
}
