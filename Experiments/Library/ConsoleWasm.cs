// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

/// <summary>Compile the complete Console control flow into a WebAssembly
/// module. Text values are host references. The only imports are the
/// individual string and stream operations needed by the program.</summary>
public static partial class ConsoleWasm
{
    public static byte[] Emit(EntryPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        try { return new Writer(new ConsoleTarget.Program(package)).Build(); }
        catch (InvalidDataException error)
        {
            string entry = package.Exports is [var name] ? name : "entry package";
            string hint = package.Exports is [var main] && package.Analyze(main).Inputs is not ([] or ["int"])
                ? " Expected int main() or int main(int)." : "";
            throw new InvalidDataException($"Cannot compile {entry} to Wasm. {error.Message}{hint}", error);
        }
    }

    private sealed partial class Writer(ConsoleTarget.Program plan) : ConsoleTarget
    {
        private const byte I32 = 0x7f, I64 = 0x7e, Text = 0x6f;
        private readonly List<byte> module = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0], data = [];
        private readonly List<byte[]> signatures = [];
        private readonly Dictionary<string, (int Index, int Signature)> imports = new(StringComparer.Ordinal);
        private readonly List<byte[]> bodies = [];
        private List<byte> code = [];
        private int id, depth, local;
        private int JoinFunction => imports.Count;
        private int Compute(int cell) => JoinFunction + cell;
        private static int Value(int slot) => 2 * slot;
        private static int Status(int slot) => 2 * slot + 1;

        private int Signature(byte[] args, params byte[] results)
        {
            byte[] type = [0x60, (byte)args.Length, ..args, (byte)results.Length, ..results];
            int index = signatures.FindIndex(s => s.AsSpan().SequenceEqual(type));
            if (index >= 0) return index;
            signatures.Add(type);
            return signatures.Count - 1;
        }

        private void Section(byte tag, List<byte> section)
        {
            module.Add(tag);
            Leb(module, section.Count);
            module.AddRange(section);
        }

        private static void Name(List<byte> bytes, string s)
        {
            Leb(bytes, s.Length); // The interface uses ASCII names only.
            bytes.AddRange(Encoding.ASCII.GetBytes(s));
        }

        internal byte[] Build()
        {
            List<byte> types = [], bindings = [], functions = [], globals = [], exports = [], encoded = [];
            foreach (var cell in plan.Cells)
            {
                string? name = HostOperation(cell);
                if (name == null)
                {
                    if (cell.Op.Name.StartsWith("host.", StringComparison.Ordinal))
                        throw Unsupported($"host operation '{cell.Op.Name}' at slot {cell.Op.Id}");
                    continue;
                }
                byte[] args = cell.Op.Text != null ? [I32, I32] :
                    [..cell.Inputs.Select(i => plan.Cells[i - 1].Text ? Text : I32)];
                int signature = Signature(args, I32, cell.Text ? Text : I32);
                if (imports.TryGetValue(name, out var previous))
                {
                    if (previous.Signature != signature)
                        throw Unsupported($"conflicting signatures for give.{name} at slot {cell.Op.Id}");
                    continue;
                }
                imports.Add(name, (imports.Count, signature));
                Name(bindings, "give");
                Name(bindings, name);
                bindings.Add(0); // function import
                Leb(bindings, signature);
            }
            Leb(functions, plan.Cells.Count + 2);
            Leb(functions, Signature([I32, I32], I32));
            int need = Signature([], I32);
            foreach (var _ in plan.Cells) Leb(functions, need);
            Leb(functions, Signature(plan.Argument ? [I32] : [], I32, I32));
            Leb(types, signatures.Count);
            foreach (var signature in signatures) types.AddRange(signature);
            Section(1, types);
            if (imports.Count != 0)
            {
                List<byte> section = [];
                Leb(section, imports.Count);
                section.AddRange(bindings);
                Section(2, section);
            }
            Section(3, functions);

            JoinBody();
            Emit(plan);
            Main();
            bool literals = imports.ContainsKey("literal");
            if (literals)
            {
                // Even an empty literal needs addressable memory for (0, 0).
                int pages = data.Count == 0 ? 1 : 1 + (data.Count - 1) / 65536;
                List<byte> memory = [1, 1];
                Leb(memory, pages);
                Leb(memory, pages);
                Section(5, memory);
            }
            Leb(globals, 2 + plan.Cells.Count * 2);
            Integer(); // active invocation
            Integer(); // argument
            foreach (var cell in plan.Cells)
            {
                if (cell.Text) globals.AddRange([Text, 1, 0xd0, Text, 0x0b]);
                else Integer();
                Integer();
            }
            void Integer() => globals.AddRange([I32, 1, 0x41, 0, 0x0b]);
            Section(6, globals);
            exports.Add((byte)(literals ? 2 : 1));
            Name(exports, "run");
            exports.Add(0);
            Leb(exports, Compute(plan.Cells.Count + 1));
            if (literals)
            {
                Name(exports, "memory");
                exports.AddRange([2, 0]);
            }
            Section(7, exports);
            Leb(encoded, bodies.Count);
            foreach (var body in bodies)
            {
                Leb(encoded, body.Length);
                encoded.AddRange(body);
            }
            Section(10, encoded);
            if (data.Count > 0)
            {
                List<byte> segment = [1, 0, 0x41, 0, 0x0b];
                Leb(segment, data.Count);
                segment.AddRange(data);
                Section(11, segment);
            }
            return [..module];
        }

        private void Push(params ReadOnlySpan<byte> opcodes) => code.AddRange(opcodes);
        private void Index(byte op, int index) { code.Add(op); Leb(code, index); }
        private void Literal(int value) { code.Add(0x41); Leb(code, value, true); }
        private void Get(int index) => Index(0x23, index);
        private void Set(int index) => Index(0x24, index);
        private void Current() => Index(0x20, local);
        private void Save() => Index(0x21, local);
        private void Load(int input) => Get(Value(input));
        private void Store() => Set(Value(id));
        private void Close()
        {
            Push(0x0b);
            bodies.Add([..code]);
            code.Clear();
        }

        // Keep the first failure and the first mandatory I/O failure.
        private void JoinBody()
        {
            Push(0); // no locals
            Pick(255);
            Pick(0xff00);
            Push(0x72);
            Close();
            void Pick(int mask)
            {
                Push(0x20, 0); Literal(mask); Push(0x71, 0x04, I32, 0x20, 0, 0x05, 0x20, 1, 0x0b);
                Literal(mask); Push(0x71);
            }
        }

        private void Main()
        {
            local = plan.Argument ? 1 : 0;
            Push(1, 1, I32);
            // The same instance can be called again after completion. An
            // import cannot recursively enter its unfinished invocation.
            Get(0); Push(0x04, 0x40, 0x00, 0x0b);
            Literal(1); Set(0);
            if (plan.Argument) { Push(0x20, 0); Set(1); }
            foreach (int root in plan.Roots) Join(root);
            Current(); Literal(255); Push(0x71);
            Current(); Push(0x04, I32); Literal(0); Push(0x05); Load(plan.Result); Push(0x0b);
            foreach (var cell in plan.Cells)
            {
                Reset(cell.Id);
            }
            Literal(0); Set(0);
            Close();
        }

        protected override void Begin(Cell cell)
        {
            id = cell.Id;
            local = depth = 0;
            Push(2, 1, I32, 1, I64); // fault and wide arithmetic scratch
            Get(Status(id)); Push(0x04, 0x40);
            Get(Status(id)); Literal(1); Push(0x6b, 0x0f, 0x0b);
            Push(0x02, 0x40); // branch here to cache a skipped or failed slot
        }
        protected override void Finish()
        {
            Push(0x0b);
            Current(); Literal(1); Push(0x6a); Set(Status(id));
            Current();
            Close();
        }
        protected override void Join(int input)
        {
            Current(); Index(0x10, Compute(input)); Index(0x10, JoinFunction); Save();
        }
        protected override void Check() { Current(); Index(0x0d, depth); }
        protected override void Guard(int input)
        {
            Load(Math.Abs(input));
            if (input > 0) Push(0x45);
            Index(0x0d, depth);
        }
        protected override void Observe(bool code)
        {
            Current(); Literal(8); Push(0x76, 0x04, 0x40);
            Current(); Literal(8); Push(0x76); Literal(257); Push(0x6c); Save();
            Index(0x0c, depth + 1);
            Push(0x0b);
            if (!code) return;
            Current(); Store(); Fail(0);
        }
        protected override void ChooseSuccess()
        {
            Current(); Push(0x45, 0x04, 0x40);
            depth++;
        }
        protected override void Choose(int input)
        {
            Load(input); Push(0x04, 0x40);
            depth++;
        }
        protected override void Otherwise() => Push(0x05);
        protected override void End() { depth--; Push(0x0b); }
        protected override void Fail(int status) { Literal(status); Save(); }
        private void Reset(int slot)
        {
            Literal(0); Set(Status(slot));
            if (plan.Cells[slot - 1].Text) Push(0xd0, Text);
            else Literal(0);
            Set(Value(slot));
        }
        protected override void OpenLoop(Loop loop)
        {
            Load(loop.Seed); Set(Value(loop.State));
            if (loop.Start == 0) Literal(0);
            else Load(loop.Start);
            Set(Value(loop.Index));
            Push(0x02, 0x40, 0x03, 0x40); // block, loop
            depth += 2;
            Load(loop.Index); Load(loop.End);
            Push(0x4e, 0x0d, 1); // signed index >= end
            for (int i = loop.Index + 1; i <= loop.Last; i++) Reset(i);
        }
        protected override void CloseLoop(Loop loop)
        {
            Load(loop.Stop);
            Load(loop.Next); Set(Value(loop.State));
            Push(0x0d, 1);
            Load(loop.Index); Literal(1); Push(0x6a); Set(Value(loop.Index));
            Push(0x0c, 0, 0x0b, 0x0b);
            depth -= 2;
        }
        protected override void Present() { Literal(1); Store(); }
        protected override void Copy(int input) { Load(input); Store(); }
    }
}
