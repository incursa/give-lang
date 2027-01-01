// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class NumericWasm
{
    /// <summary>Compile a closed integer map. Input and destination are byte
    /// windows of little-endian signed 32-bit cells. Return status and bytes
    /// written. A failure publishes no cells.</summary>
    public static byte[] EmitMap(MapPlan map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Operation != null)
            throw new InvalidDataException("GV3010: Wasm integer maps require a closed item without a host capability.");
        return new Writer { Source = 0, Writes = true }.Build(map);
    }

    private sealed partial class Writer
    {
        internal byte[] Build(MapPlan map)
        {
            const int length = 0, count = 1, index = 2, item = 3, first = 4;
            Start(1, first + 2 * map.Item.Steps.Length);
            Get(length); Literal(MaxBytes); Fail(Op.Gt, 5);
            Get(length); Literal(3); Emit(Op.And); Fail(Op.Truth, 5);
            Get(length); Literal(2); Emit(Op.Ushr); Set(count);
            Loop(index, count, () =>
            {
                Get(index); Literal(2); Emit(Op.Shl); Set(item);
                Get(item); body.Add(0xa7);
                LoadLocal(Source); Get(item); Emit(Op.Add);
                body.AddRange([0xa7, 0x34, 0, 0]); // i64.load32_s
                Set(item);
                MapItem(map, item, first, false);
                PrivateMemory(0x3e, 0);
            });
            CheckDestination(length);
            PublishPrivate(0, length);
            Exit(0, length);
            End();
            return Module(4, MaxBufferPages, (MaxBytes + 65535) / 65536);
        }

        // A pure graph can share both successful and fallible subexpressions.
        // Compile each slot once. Carry its fault alongside its value until a
        // guard, After edge or selected operand demands it. This keeps code
        // linear in the graph and preserves the first demanded failure.
        private void MapItem(MapPlan map, int input, int first, bool checkOverflow)
        {
            int Value(int id) => first + 2 * (id - 1);
            int Fault(int id) => Value(id) + 1;
            var plan = map.Item;
            foreach (int id in plan.ReachableSlots())
            {
                var a = plan.Steps[id - 1].Activity;
                var args = a.Inputs;
                int status = Fault(id);
                Literal(0); Set(status);
                body.AddRange([0x02, 0x40]); // block for a skipped or failed slot

                void Demand(int slot)
                {
                    Get(Fault(slot)); Set(status);
                    Get(status); body.AddRange([0xa7, 0x0d, 0]); // br_if status
                }
                foreach (int guard in a.Guards)
                {
                    int slot = Math.Abs(guard);
                    Demand(slot);
                    Get(Value(slot)); body.Add(0x50);
                    if (guard < 0) body.Add(0x45);
                    body.AddRange([0x0d, 0]);
                }
                foreach (int dependency in a.After) Demand(dependency);
                if (a.Form == Form.Select)
                {
                    Demand(args[0]);
                    void Arm(int slot)
                    {
                        Get(Fault(slot)); Set(status);
                        Get(Value(slot)); Set(Value(id));
                    }
                    Get(Value(args[0])); If(Op.Truth);
                    Arm(args[1]); Else(); Arm(args[2]); End();
                }
                else
                {
                    foreach (int slot in args) Demand(slot);
                    if (a.Form == Form.Argument) Get(input);
                    else if (a.Form == Form.Constant) Literal(a.Literal!.Value);
                    else if (a.Name == "Copy") Get(Value(args[0]));
                    else MapBinary(a.Name, Value(args[0]), Value(args[1]), status, checkOverflow);
                    Set(Value(id));
                }
                End();
            }
            Get(Fault(plan.Result)); If(Op.Truth);
            Get(Fault(plan.Result)); body.Add(0xa7); Literal(0); body.Add(0x0f);
            End();
            Get(Value(plan.Result));
        }

        private void MapBinary(string name, int left, int right, int status, bool checkOverflow)
        {
            void RejectIf(Op condition, int error)
            {
                If(condition);
                Literal(error); Set(status);
                body.AddRange([0x0c, 1]); // exit the current slot block
                End();
            }
            if (name is "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
            {
                // Check before the native i32 operations mask the count.
                Get(right); Literal(31); RejectIf(Op.UnsignedGt, 3);
                Get(left); body.Add(0xa7);
                Get(right); body.Add(0xa7);
                body.Add(name switch
                {
                    "Shl" => 0x74, "Shr" => 0x75, "Ushr" => 0x76,
                    "RotateLeft" => 0x77, _ => 0x78
                });
                body.Add(0xac);
                return;
            }
            // Widen before division. MIN / -1 can be narrowed or rejected
            // according to the stage, and MIN % -1 is always zero.
            if (name is "Div" or "Mod") { Get(right); RejectIf(Op.Eqz, 2); }
            Get(left); Get(right);
            Emit(name switch
            {
                "Add" => Op.Add, "Sub" => Op.Sub, "Mul" => Op.Mul, "Div" => Op.Div, "Mod" => Op.Rem,
                "Less" => Op.Lt, "BitAnd" => Op.And, "BitOr" => Op.Or, "BitXor" => Op.Xor,
                _ => throw new InvalidDataException($"GV3010: Unsupported Wasm map operation {name}.")
            });
            if (name is not ("Add" or "Sub" or "Mul" or "Div")) return;
            if (checkOverflow)
            {
                // This temporary is already a physical local, after all
                // window parameters and logical item slots.
                StoreLocal(scratch); LoadLocal(scratch); LoadLocal(scratch);
                Emit(Op.Signed32); RejectIf(Op.Ne, 1);
                LoadLocal(scratch);
            }
            else Emit(Op.Signed32);
        }
    }
}
