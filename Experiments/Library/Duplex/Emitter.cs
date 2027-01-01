// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library.Duplex;

// One instance per invocation. A pump visits each live slot in topological
// order and appends every newly issued request to this turn's batch.
internal sealed class Emitter(Linker module, List<Activity> slots, IReadOnlyList<int> roots, int result)
{
    private const int Running = 1, Yielded = 2, Finished = 3;
    private const int Empty = 0, Pending = -1, Success = 1, Overflow = 2, ProviderFault = 3,
        BadResponse = 4, BadInteger = 5;
    private const int Rejected = -1, Done = 8;
    private const byte I32 = 0x7f, I64 = 0x7e;
    private const int Count = 1, Address = 2;
    private readonly List<byte> code = [];
    private readonly Dictionary<int, int> lengths = [];
    private int Phase => module.FirstGlobal;
    private int State(int id) => Phase + 3 * id - 2;
    private int Value(int id) => Phase + 3 * id - 1;
    private int Conversion(int id) => Phase + 3 * id;

    public byte[] Build()
    {
        List<byte> functions = [];
        Op(2, 1, I64, 2, I32); // arithmetic scratch, batch count and record address
        Set(Phase, Running);
        foreach (var a in slots) Visit(a);
        // Wait for all roots, even on failure. Keep fault selection in
        // root order regardless of the order in which the host replied.
        foreach (int root in roots)
        {
            Get(State(root)); Number(Success); Op(0x48); If();
            Set(Phase, Yielded);
            Number(0); Local(Count);
            Op(0x0f);
            End();
        }
        Set(Phase, Finished);
        foreach (int root in roots)
        {
            Get(State(root)); Number(Success); Op(0x47); If();
            Number(0); Get(State(root)); Op(0x6b); Number(0); Op(0x0f);
            End();
        }
        Number(Done); Get(Value(result));
        Body(functions);

        Op(0); // start()
        Get(Phase); If(); Reject(); End();
        Index(0x10, module.FirstFunction);
        Body(functions);

        Op(0); // complete(occurrence, status, value)
        Get(Phase); Number(Yielded); Op(0x47); If(); Reject(); End();
        foreach (var a in slots.Where(a => a.Effect != Effect.Pure))
        {
            Local(0); Number(a.Id); Op(0x46);
            Get(State(a.Id)); Number(Pending); Op(0x46, 0x71); If();
            Local(1); Number(Success); Op(0x47);
            Local(1); Number(ProviderFault); Op(0x47, 0x71);
            if (a.Name == Lowering.Read) { Local(1); Number(BadInteger); Op(0x47, 0x71); }
            If(); Reject(); End();

            Local(1); Put(State(a.Id));
            if (a.Name == Lowering.Send)
            {
                Local(1); Number(Success); Op(0x46); If();
                Set(Conversion(a.Id), BadResponse);
                Local(2); Number(Linker.PacketLimit); Op(0x4d); If(); // unsigned <=
                Local(2); Index(0x10, module.Decoder); Put(Value(a.Id));
                Op(0x45); If(); Set(Conversion(a.Id), Success); End();
                End();
                End();
            }
            else if (a.Name == Lowering.Read)
            {
                // Malformed text is still a successfully consumed line.
                Local(1); Put(Conversion(a.Id));
                Local(1); Number(BadInteger); Op(0x46); If(); Set(State(a.Id), Success); End();
                Local(2); Put(Value(a.Id));
            }
            else { Local(2); Put(Value(a.Id)); }
            Index(0x10, module.FirstFunction); Op(0x0f);
            End();
        }
        Reject();
        Body(functions);
        return module.Finish(1 + 3 * slots.Max(a => a.Id), functions);
    }

    private void Visit(Activity a)
    {
        int state = State(a.Id);
        int[] dependencies = [.. a.After.Concat(a.Inputs).Distinct()];
        Op(0x02, 0x40); // break out if already issued or any dependency is still pending
        Get(state); Op(0x0d, 0);
        foreach (int id in dependencies)
        {
            Get(State(id)); Number(Success); Op(0x48, 0x0d, 0);
        }
        foreach (int id in dependencies)
        {
            Get(State(id)); Number(Success); Op(0x47); If();
            Get(State(id)); Put(state);
            Op(0x0c, 1); // leave the slot with its first failed prerequisite
            End();
        }
        if (a.Effect != Effect.Pure)
        {
            Set(state, Pending);
            Local(Address); Number(a.Id); Store(0);
            if (a.Name == Lowering.Write)
            {
                int source = a.Inputs.Single();
                Local(Address); Get(Value(source)); Store(4);
                Local(Address); Number(lengths.GetValueOrDefault(source, -1)); Store(8);
            }
            else if (a.Name is Lowering.Read or Lowering.Send)
            {
                // A previous turn or an HTTP packet may have used these bytes.
                Local(Address); Number(0); Store(4);
                Local(Address); Number(0); Store(8);
            }
            else throw new InvalidDataException("Unknown provider.");
            Local(Address); Number(Linker.RecordSize); Op(0x6a); Index(0x21, Address);
            Local(Count); Number(1); Op(0x6a); Index(0x21, Count);
        }
        else if (a.Name == "Text")
        {
            var (offset, length) = module.AddText(a.Text!);
            lengths.Add(a.Id, length);
            Set(Value(a.Id), offset);
            Set(state, Success);
        }
        else if (a.Name == "Const")
        {
            Set(Value(a.Id), a.Literal!.Value);
            Set(state, Success);
        }
        else if (a.Name is "ParseInt" or "Decode" or "FormatInt" or "Copy")
        {
            int source = a.Inputs.Single();
            Get(Value(source)); Put(Value(a.Id));
            if (a is { Name: "Copy", Type: "text" })
            {
                // A line returned through a helper can be malformed without
                // failing the read. Only ParseInt observes conversion failure.
                Get(Conversion(source)); Put(Conversion(a.Id));
                if (lengths.TryGetValue(source, out var size)) lengths.Add(a.Id, size);
            }
            if (a.Name is "ParseInt" or "Decode") Get(Conversion(source));
            else Number(Success);
            Put(state);
        }
        else if (a.Name is "Add" or "Sub" or "Mul")
        {
            foreach (int input in a.Inputs) { Get(Value(input)); Op(0xac); } // i64.extend_i32_s
            Op(a.Name switch { "Add" => (byte)0x7c, "Sub" => (byte)0x7d, _ => (byte)0x7e });
            Op(0x22, 0, 0xa7, 0xac, 0x20, 0, 0x52); // compare with sign-extended low word
            If(); Set(state, Overflow);
            Op(0x05); Local(0); Op(0xa7); Put(Value(a.Id)); Set(state, Success);
            End();
        }
        else throw new InvalidDataException($"Unsupported operation {a.Name} at slot {a.Id}.");
        End();
    }

    private void Body(List<byte> functions)
    {
        End(); Leb(functions, code.Count); functions.AddRange(code); code.Clear();
    }
    private void Op(params ReadOnlySpan<byte> bytes) => code.AddRange(bytes);
    private void Index(byte op, int i) { code.Add(op); Leb(code, i); }
    private void Local(int i) => Index(0x20, i);
    private void Get(int i) => Index(0x23, i);
    private void Put(int i) => Index(0x24, i);
    private void Number(int n) { code.Add(0x41); Leb(code, n, true); }
    private void Set(int i, int n) { Number(n); Put(i); }
    private void If() => Op(0x04, 0x40);
    private void End() => Op(0x0b);
    private void Store(byte offset) => Op(0x36, 2, offset); // aligned i32.store
    private void Reject() { Number(Rejected); Number(0); Op(0x0f); }
}
