// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using static Monad.Library.WasmEncoding;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // Share the cache, scheduling and failure paths across all slots.
        // Only a missing cell needs an indirect call to the private table.
        // The caller supplies the frame, local slot and compiled producer.
        private void EvaluateCell()
        {
            Get(0); Get(1); Host("read", "ri"); int value = Save(Ref);
            Get(value); Op(0xd1); If();
            Global(Depth); Number(BatchDepth); Op(0x4f);
            If(); Get(0); Get(2); Get(1); Struct(Capture); Op(0x08, 1); End();
            Global(Depth); Add(1); PutGlobal(Depth);
            CaptureFailure(() =>
            {
                Get(0); Get(2); Op(0x11); Leb(code, Signature("r", "r")); Op(0);
            });
            Set(value);
            Global(Depth); Add(-1); PutGlobal(Depth);
            Get(0); Get(1); Get(value); Host("write", "rir", "");
            End();
            Test(value, Capture);
            If(); Get(value); Call(Force); Op(0x0f); End();
            Get(value); Host("settled", "r");
        }

        // A partial call must keep its exact argument bindings. Recreating
        // the child on retry can lose all progress on a newly built thunk.
        // Slot zero is private. Only suspended callers need its side table,
        // indexed by the caller's activity because several calls in one
        // frame can be waiting on each other through their arguments.
        private void Pause()
        {
            As(1, Cells); Number(0); ArrayGet(Cells);
            int saved = Save(Ref);
            Get(saved); Op(0xd1); If();
            Length(1, Cells); NewArray(Cells); Set(saved);
            As(1, Cells); Number(0); Get(saved); ArraySet(Cells);
            End();
            As(saved, Cells); Get(2);
            Get(3); Get(4); Box(); Op(0xfb, 8, Cells, 2);
            ArraySet(Cells);
            Get(0); Op(0x08, 1); // continue unwinding the suspension
        }

        private void Resume()
        {
            As(0, Cells); Number(0); ArrayGet(Cells);
            int saved = Save(Ref);
            Get(saved); Op(0xd1); If(); Null(); Op(0x0f); End();
            Element(saved, 1, Cells);
            As(saved, Cells); Get(1); Null(); ArraySet(Cells);
        }

        private void Restore(int slot, bool loop)
        {
            if (!standalone) return;
            Get(0); Number(slot); Host("resume", "ri"); Tee(1); Op(0xd1, 0x45);
            If();
            As(1, Cells); Number(0); ArrayGet(Cells); Set(2);
            if (loop) { As(1, Cells); Number(1); ArrayGet(Cells); Unbox(); Set(6); }
            End();
        }

        private void ChildFrame(Action bind)
        {
            if (!standalone) { bind(); return; }
            Get(1); Op(0xd1);
            If(); bind();
            Else(); Null(); Set(1); End();
        }

        private void Invoke(int slot, string name, bool loop, bool complete = false)
        {
            if (!standalone)
            {
                Get(2); Call(methods[name].Result);
                if (complete) Call(Complete);
                return;
            }
            InvokeChild(name, 2, complete, () =>
            {
                Get(0); Number(slot); Get(2);
                if (loop) Get(6); else Number(0);
            });
        }

        private void InvokeChild(string name, int child, bool complete, Action continuation)
        {
            // Catch only the suspension tag. Give failures keep their
            // original ordering and reach the surrounding observation.
            Op(2, Ref, 2, Ref, 0x1f, 0x40, 1, 0, 1, 0);
            var (first, result) = methods[name];
            Get(child); Number(result - first + 1); Number(result); Host("demand", "rii");
            if (complete) Call(Complete);
            Op(0x0c, 2); End(); Op(0); End();
            continuation();
            Host("pause", "rriri", ""); Op(0); End();
        }
    }
}
