// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Computation.Frozen;
using static Monad.Library.WasmEncoding;

namespace Monad.Library;

/// <summary>Emit a closed, pure entry for the browser value host. Each
/// operation is compiled to a Wasm function. No source or plan is needed at
/// invocation. The host supplies storage and individual value primitives.</summary>
public static partial class BrowserWasm
{
    public static byte[] Emit(EntryPackage package, string entry)
    {
        return new Writer(false).Build(CheckEntry(package, entry));
    }

    private static EntrySummary CheckEntry(EntryPackage package, string entry, bool allowScalar = false)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (!package.Exports.Contains(entry, StringComparer.Ordinal))
            throw Unsupported("expected an exported entry");
        var root = package.Analyze(entry);
        if (!root.Requirements.IsEmpty) throw Unsupported("expected a closed entry without capabilities");
        if (package.Library != null && !allowScalar) throw Unsupported("cannot host linked scalar calls");
        if (!root.Inputs.All(Public) || !Public(root.Output))
            throw Unsupported("entry ports must be text, bytes, int, bool or char");
        return root;
    }

    private static bool Public(string type) => type is "text" or "bytes" or "int" or "bool" or "char";

    private static InvalidDataException Unsupported(string detail) =>
        new($"GV3010: Browser Wasm {detail}.");

    private sealed partial class Writer(bool standalone)
    {
        private const byte Int = 0x7f;
        private byte Ref => standalone ? (byte)0x6e : (byte)0x6f;
        private const int Force = 0, Complete = 1;
        private readonly Dictionary<string, (int Start, int Result)> methods = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> signatures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (int Index, int Type)> imports = new(StringComparer.Ordinal);
        private readonly List<string> text = [];
        private readonly List<byte[]> bytes = [];
        private readonly Dictionary<string, byte[]> columns = new(StringComparer.Ordinal);
        // Calls have deferred indices. Equal instruction bytes alone would
        // merge producers that invoke different functions or at different sites.
        private readonly record struct SlotBody(List<byte> Code, List<(int At, int Index)> Calls)
        {
            public bool Equals(SlotBody other) =>
                CollectionsMarshal.AsSpan(Code).SequenceEqual(CollectionsMarshal.AsSpan(other.Code)) &&
                CollectionsMarshal.AsSpan(Calls).SequenceEqual(CollectionsMarshal.AsSpan(other.Calls));

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.AddBytes(CollectionsMarshal.AsSpan(Code));
                foreach (var call in Calls) hash.Add(call);
                return hash.ToHashCode();
            }
        }

        private readonly List<SlotBody> functions = [];
        private readonly Dictionary<SlotBody, int> bodiesByCode = [];
        private readonly List<int> tableSlots = [];
        private int lastLocal;
        private List<byte> code = [];
        private List<(int At, int Index)> calls = [];
        private int start;

        private readonly Dictionary<string, int> frameSizes = new(StringComparer.Ordinal);

        internal byte[] Build(EntrySummary root, EntrySummary? diagnostic = null, ScalarComposition? library = null,
            EntrySummary? details = null)
        {
            var closure = root.Dependencies.Append(root);
            if (diagnostic != null) closure = closure.Concat(diagnostic.Dependencies).Append(diagnostic);
            if (details != null) closure = closure.Concat(details.Dependencies).Append(details);
            var members = Members(closure, library);
            usesWide = standalone && members.Any(m => m.Plan.Steps.Any(s => NeedsWideWord(s.Activity)));
            usesPieces = standalone && members.Any(m => m.Plan.Steps.Any(s =>
                s.Activity.Name is "ConcatBytes" or "ReplaceByte" or "Slice"));
            observesFailures = standalone && members.Any(m => m.Plan.Steps.Any(s =>
                s.Activity.Name is "FailureCode" or "ValueOrDefault" or "Recover" or "RecordError" or "RecoverRecord"));
            int next = 2;
            foreach (var member in members)
            {
                var plan = member.Plan;
                if (plan.Roots is not [var id] || id != plan.Result || plan.Steps.Any(s =>
                    s.Activity.Effect != Effect.Pure || s.Previous != null || !s.Predecessors.IsDefaultOrEmpty))
                    throw Unsupported($"requires a single pure result in {member.Name}");
                methods.Add(member.Name, (next, next + plan.Result - 1));
                frameSizes.Add(member.Name, plan.Steps.Length + 1);
                next += plan.Steps.Length;
            }
            Signature("r", "r");
            Helpers();
            foreach (var member in members)
            {
                scope = member.Scope;
                start = methods[member.Name].Start;
                foreach (var step in member.Plan.Steps)
                {
                    Begin();
                    Slot(member.Plan, step.Activity);
                    Finish();
                }
            }
            scope = null;
            return standalone ? StandaloneModule(root, diagnostic, details) : Module(root);
        }

        private void Begin()
        {
            // Parameter 0 holds the invocation frame. Locals 1..5 hold
            // references, 6..8 are i32 and 9 is the wide arithmetic result.
            code = [];
            calls = [];
            lastLocal = 0;
        }

        private void Finish()
        {
            End();
            byte[] prefix = (standalone ? lastLocal : 9) switch
            {
                0 => [0],
                <= 5 => [1, (byte)lastLocal, Ref],
                <= 8 => [2, 5, Ref, (byte)(lastLocal - 5), Int],
                9 => [3, 5, Ref, 3, Int, 1, I64],
                _ => throw Unsupported("invalid producer local")
            };
            code.InsertRange(0, prefix);
            for (int i = 0; i < calls.Count; i++) calls[i] = (calls[i].At + prefix.Length, calls[i].Index);
            // Keep every logical table position. A shared body still receives
            // the exact frame and slot belonging to this demand.
            var body = new SlotBody(code, calls);
            if (!standalone) { functions.Add(body); return; }
            if (!bodiesByCode.TryGetValue(body, out int index))
            {
                bodiesByCode.Add(body, index = functions.Count);
                functions.Add(body);
            }
            tableSlots.Add(index);
        }

        private int Signature(string args, string result)
        {
            string key = args + ":" + result;
            if (!signatures.TryGetValue(key, out int index))
                signatures.Add(key, index = signatures.Count + (standalone ? GcTypes : 0));
            return index;
        }

        private void Host(string name, string args, string result = "r")
        {
            int type = Signature(args, result);
            if (!imports.TryGetValue(name, out var binding))
                imports.Add(name, binding = (imports.Count, type));
            if (binding.Type != type) throw Unsupported($"has inconsistent import signatures for {name}");
            code.Add(0x10);
            Leb(code, binding.Index);
        }

        // Resolve function indices after all used imports are known. Table
        // indices are local to this module and never include host functions.
        private void Call(int index) { code.Add(0x10); calls.Add((code.Count, index)); }
        private void FunctionRef(int index) { code.Add(0xd2); calls.Add((code.Count, index)); }
        private void LocalInstruction(byte opcode, int index)
        {
            lastLocal = Math.Max(lastLocal, index);
            code.Add(opcode); Leb(code, index);
        }
        private void Get(int index) => LocalInstruction(0x20, index);
        private void Set(int index) => LocalInstruction(0x21, index);
        private void Tee(int index) => LocalInstruction(0x22, index);
        private void Number(int value) { code.Add(0x41); Leb(code, value, true); }
        private void Box() => Host("box", "i");
        private void Unbox() => Host("integer", "r", "i");
        private void If(byte result = 0x40) => code.AddRange([4, result]);
        private void Else() => code.Add(5);
        private void End() => code.Add(11);
        private void Drop() => code.Add(0x1a);
        private void Demand(int slot)
        {
            Get(0);
            if (standalone) { Number(slot); Number(start + slot - 1); Host("demand", "rii"); }
            else Call(start + slot - 1);
        }
        private void Integer(int slot) { Demand(slot); Unbox(); }
        private void FailIf(int status)
        {
            If(); Number(status); Host("fail", "i", ""); code.Add(0); End();
        }

        private void Body(List<byte> bodies, List<byte> instructions, List<(int At, int Index)> fixups)
        {
            List<byte> body = [];
            int previous = 0;
            foreach (var (at, target) in fixups)
            {
                while (previous < at) body.Add(instructions[previous++]);
                Leb(body, imports.Count + (standalone ? tableSlots[target] : target));
            }
            while (previous < instructions.Count) body.Add(instructions[previous++]);
            Leb(bodies, body.Count); bodies.AddRange(body);
        }

        private byte[] Module(EntrySummary root)
        {
            List<byte> image = [0, 0x61, 0x73, 0x6d, 1, 0, 0, 0];
            static void Name(List<byte> dst, string name)
            {
                byte[] value = Encoding.UTF8.GetBytes(name);
                Leb(dst, value.Length); dst.AddRange(value);
            }
            void Section(byte tag, List<byte> payload)
            {
                image.Add(tag); Leb(image, payload.Count); image.AddRange(payload);
            }

            List<byte> types = [], bindings = [], declarations = [], table = [1, 0x70, 1];
            List<byte> exports = [1], elements = [1, 0, 0x41, 0, 11], bodies = [];
            Leb(types, signatures.Count);
            foreach (string key in signatures.Keys)
            {
                types.Add(0x60);
                foreach (string list in key.Split(':'))
                {
                    Leb(types, list.Length);
                    foreach (char port in list)
                        types.Add(port switch { 'r' => Ref, 'f' => 0x70, 'i' => Int, _ => throw new InvalidOperationException() });
                }
            }
            Section(1, types);
            Leb(bindings, imports.Count);
            foreach (var (name, binding) in imports)
            {
                Name(bindings, "give"); Name(bindings, name); bindings.Add(0);
                Leb(bindings, binding.Type);
            }
            Section(2, bindings);
            Leb(declarations, functions.Count);
            Leb(elements, functions.Count);
            Leb(bodies, functions.Count);
            for (int i = 0; i < functions.Count; i++)
            {
                declarations.Add(0);
                Leb(elements, imports.Count + i);
                var (instructions, fixups) = functions[i];
                Body(bodies, instructions, fixups);
            }
            Section(3, declarations);
            Leb(table, functions.Count); Leb(table, functions.Count);
            Section(4, table);
            Name(exports, "run"); exports.Add(0);
            Leb(exports, imports.Count + methods[root.Name].Result);
            Section(7, exports);
            Section(9, elements);
            Section(10, bodies);

            // Only constants, typed column headers and the entry signature
            // cross the host boundary. No functions or steps are serialized.
            List<byte> values = [];
            Name(values, "give.browser.values");
            values.AddRange(JsonSerializer.SerializeToUtf8Bytes(new
            {
                inputs = root.Inputs, output = root.Output, text, bytes, columns,
                limit = Monad.Runtime.Library.MaxUnits, maxCount = ColumnOperation.MaxCount
            }));
            Section(0, values);
            return [.. image];
        }
    }
}
