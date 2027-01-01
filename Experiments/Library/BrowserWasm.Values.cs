// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        private void Intrinsic(string name)
        {
            if (integerBodies.TryGetValue(name, out var integer)) { integer(); return; }
            if (routes.TryGetValue(name, out var route)) { Compose(route); return; }
            switch (name)
            {
                case "box": Get(0); Struct(Word); return;
                case "integer": Field(0, Word, 0); return;
                case "fail": Get(0); Op(0x08, 0); return;
                case "settled":
                    Test(0, Failure); If();
                    FailureCode(0); int status = Save();
                    Get(status); If(); Get(status); Op(0x08, 0); End();
                    Null(); Op(0x0f); End();
                    Get(0); return;
                case "demand": EvaluateCell(); return;
                case "frame":
                    if (LimitFrames)
                    {
                        Global(Frames); Number(Limit); Op(0x4f); If(); Op(0); End();
                        Global(Frames); Add(1); PutGlobal(Frames);
                    }
                    Get(0); NewArray(Cells); return;
                case "product": Get(0); NewArray(Cells); Struct(Product); return;
                case "fields":
                    Test(0, Product); If(Int);
                    Field(0, Product, 0); Cast(Cells); Op(0xfb, 15);
                    Else(); Number(0); End(); return;
                case "read":
                    Storage(); Get(1); ArrayGet(Cells);
                    int value = Save(Ref);
                    Test(value, Capture); If();
                    Field(value, Capture, 1); Number(0); Op(0x48);
                    If(); Field(value, Capture, 0); Op(0x0f); End(); End();
                    Get(value); return;
                case "write":
                    Storage(); Get(1); Get(2); ArraySet(Cells); return;
                case "next":
                    Get(0); Get(1); Op(0xfb, 8, Cells, 2); return;
                case "capture":
                    Get(0); Get(1); Host("read", "ri");
                    int cell = Save(Ref);
                    Get(cell); Op(0xd1); If(Ref);
                    Get(0); Get(2); Get(1); Struct(Capture);
                    Else(); Get(cell); End(); return;
                case "target":
                    Test(0, Capture); If(Int);
                    Field(0, Capture, 1); Else(); Number(-1); End(); return;
                case "owner":
                    Field(0, Capture, 0); return;
                case "remember":
                    As(0, Capture); Get(1); Op(0xfb, 5, Capture, 0);
                    As(0, Capture); Number(-1); Op(0xfb, 5, Capture, 1);
                    Get(1); return;
                case "resume": Resume(); return;
                case "pause": Pause(); return;
                case "resolve": Resolve(); return;
                case "CountAppend":
                    Value(0); Value(1); Op(0x4f); FailIf(5);
                    Value(1); Number(ColumnOperation.MaxCount); Op(0x4b); FailIf(5);
                    Value(0); Add(1); Box(); return;
                case "CountReplace":
                    Value(0); Number(ColumnOperation.MaxCount); Op(0x4b); FailIf(5);
                    Value(1); Value(0); Op(0x4f); FailIf(3);
                    Get(0); return;
                case "Byte":
                    Value(0); Number(255); Op(0x4b); FailIf(1);
                    Value(0); Op(0xfb, 8, Octets, 1); return;
                case "ByteCount": case "ByteAt": case "ReplaceByte": case "Slice": case "ConcatBytes":
                case "pieceSize": case "height": case "branch": case "balance": case "join":
                case "copyBytes": case "range": case "change":
                    ByteOperation(name); return;
                case "raw":
                    if (usesPieces) FlattenBytes();
                    if (columns.Count == 0) { Get(0); return; }
                    break;
            }
            if (TextOperation(name) || LineOperation(name)) return;
            if (ColumnPrimitive(name)) return;
            throw Unsupported($"cannot lower standalone operation {name}");
        }

        private void Storage()
        {
            Test(0, Product); If(Ref); Field(0, Product, 0); Else(); Get(0); End();
            Cast(Cells);
        }

        private void Raw(int id) { Get(id); Host("raw", "r"); Cast(Octets); }

        // Run the export and its suspended producers in one loop. Resuming
        // from a saved frame turns each completed dependency into a cache
        // hit, even if evaluation constructed that dependency during a call.
        private void Resolve()
        {
            Get(0); Null(); Op(0xfb, 8, Cells, 2); int pending = Save(Ref);
            int result = Local(Ref), next = Local(Ref);
            Op(3, 0x40); // loop
            Number(0); PutGlobal(Depth);
            Op(2, Ref, 0x1f, 0x40, 1, 0, 1, 0);
            // A suspended parent may own the handler. Settle the failed
            // capture first, then resume that parent to observe its result.
            CaptureFailure(() => { As(pending, Cells); Number(0); ArrayGet(Cells); Call(Force); });
            Set(result);
            As(pending, Cells); Number(1); ArrayGet(Cells); Tee(pending); Op(0xd1);
            If();
            Get(result); RethrowFailure(); Op(0x0f);
            End();
            Op(0x0c, 2); // retry the parent after the dependency settled
            End(); Op(0); End();
            Set(next); Get(next); Get(pending); Op(0xfb, 8, Cells, 2); Set(pending);
            Op(0x0c, 0); End(); Op(0);
        }
    }
}
