// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;

namespace Monad.ModelLanguage;

/// <summary>Experimental compact framing. Version and arithmetic profile are mandatory.</summary>
public static class CompactModel
{
    private static ReadOnlySpan<byte> Magic => "GML\0"u8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int Guards = 1, After = 2, Previous = 4, Join = 8;

    public static byte[] Write(CheckedModel model)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        void Count(int n) => writer.Write7BitEncodedInt(n);
        void Signed(int n) => writer.Write7BitEncodedInt((n << 1) ^ (n >> 31));
        void Name(string name)
        {
            writer.Write((byte)name.Length);
            foreach (char c in name) writer.Write((byte)c); // profile verified ASCII
        }
        void Refs(ImmutableArray<int> slots, bool signed = false)
        {
            Count(slots.Length);
            foreach (int slot in slots)
                if (signed) Signed(slot); else Count(slot);
        }

        void Type(string port) => Count(model.Types.Code(port));

        writer.Write(Magic);
        writer.Write((byte)model.Profile);
        if (model.Types.Owned)
        {
            Count(model.Types.Records.Count);
            foreach (var record in model.Types.Records)
            {
                Name(record.Owner);
                Name(record.Layout.Name);
                Count(record.Layout.Fields.Length);
                foreach (var field in record.Layout.Fields)
                {
                    Name(field.Name);
                    Type(record.FieldType(field));
                }
            }
        }
        if (model.Types.Linked)
        {
            Count(model.Types.Descriptors.Count);
            foreach (string port in model.Types.Descriptors)
            {
                Count(port.Length);
                writer.Write(Encoding.ASCII.GetBytes(port));
            }
        }
        if (model.Package.Library is { } library)
        {
            Count(library.Definitions.Count);
            foreach (var (key, part) in library.Definitions.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Name(key);
                writer.Write((byte)((part.InputModule == null ? 0 : 1) | (part.OutputModule == null ? 0 : 2)));
                if (part.InputModule != null) writer.Write(Convert.FromHexString(part.InputModule));
                if (part.OutputModule != null) writer.Write(Convert.FromHexString(part.OutputModule));
                Body(part.Plan.Body);
                Count(part.Plan.Functions.Count);
                foreach (var (step, function) in part.Plan.Functions.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    Name(step);
                    Body(function);
                }
            }
            Count(library.Entries.Count);
            foreach (var route in library.Entries.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
            {
                Name(route.Name);
                Count(route.Calls.Length);
                foreach (string key in route.Calls) Name(key);
            }
        }
        else if (model.Types.Linked)
        {
            // A local view needs a descriptor even with no library parts or routes.
            Count(0); Count(0);
        }
        Count(model.Imports.Length);
        foreach (var import in model.Imports)
        {
            Name(import.Name);
            Count(import.Inputs.Length);
            foreach (string input in import.Inputs) Type(input);
            Type(import.Output);
            writer.Write((byte)import.Effect);
            if (import.Resource == null) continue;
            Name(import.Resource);
            Count(import.Groups.AsSpan().Length);
            foreach (string group in import.Groups.AsSpan()) Name(group);
        }
        var visible = model.Package.Exports.ToHashSet(StringComparer.Ordinal);
        Count(model.Package.Definitions.Length);
        foreach (var (name, plan) in model.Package.Definitions)
        {
            Name(name);
            writer.Write(visible.Contains(name));
            Body(plan);
        }

        void Body(Plan plan)
        {
            int args = plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument).Count();
            Count(args);
            for (int i = 0; i < args; i++) Type(plan.Steps[i].Activity.Type);
            Type(plan.Steps[plan.Result - 1].Activity.Type);
            Count(plan.Steps.Length - args);
            foreach (var step in plan.Steps.AsSpan()[args..])
            {
                var a = step.Activity;
                int flags = (a.Guards.IsEmpty ? 0 : Guards) | (a.After.IsEmpty ? 0 : After) |
                    (step.Previous == null ? 0 : Previous) | (step.Predecessors.IsDefault ? 0 : Join);
                byte code = Vocabulary.Id(a.Name, model.Profile);
                int packed = model.Types.Owned ? code : code | (model.Types.Code(a.Type) << 5);
                writer.Write((byte)(packed | (flags == 0 ? 0 : 128)));
                if (model.Types.Owned) Type(a.Type);
                if (a.Literal is int literal) Signed(literal);
                else if (a.Bytes is { } octets)
                {
                    Count(octets.Length);
                    writer.Write(octets.ToArray());
                }
                else if (a.Text is { } text)
                {
                    byte[] bytes = Utf8.GetBytes(text);
                    Count(bytes.Length);
                    writer.Write(bytes);
                }
                else
                {
                    var op = Vocabulary.Decode(code, model.Profile);
                    if (op.TakesColumnPort) Type(op.Target(a.Name));
                    if (op.Named) Name(op.Target(a.Name));
                    if (op.Loop)
                    {
                        writer.Write((byte)a.Effect);
                        if (a.Resource != null) Name(a.Resource);
                    }
                    if (op.Name == "BlockField") Count(int.Parse(a.Name.AsSpan(11), System.Globalization.CultureInfo.InvariantCulture));
                    if (op.Name == "Field") Count(int.Parse(a.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture));
                    Refs(a.Inputs);
                }
                if (flags == 0) continue;
                writer.Write((byte)flags);
                if (!a.Guards.IsEmpty) Refs(a.Guards, signed: true);
                if (!a.After.IsEmpty) Refs(a.After);
                if (step.Previous is int previous) Count(previous);
                if (!step.Predecessors.IsDefault) Refs(step.Predecessors);
            }
            Count(plan.Result);
            Count(plan.Roots.Length - 1);
            foreach (int slot in plan.Roots.AsSpan()[1..]) Count(slot);
        }
        if (output.Length > CheckedModel.MaxBytes) throw new InvalidDataException("Compact model exceeds the host byte array capacity.");
        return output.ToArray();
    }

    public static CheckedModel Read(ReadOnlySpan<byte> data) => Read(data, ModelProfile.CheckedEntries);

    public static CheckedModel Read(ReadOnlySpan<byte> data, ModelProfile profile)
    {
        if (data.Length > CheckedModel.MaxBytes) throw new InvalidDataException("Compact model exceeds the host byte array capacity.");
        if (data.Length <= Magic.Length || !data.StartsWith(Magic) || data[Magic.Length] != (byte)profile)
            throw new InvalidDataException($"Expected GML prototype 0 with profile {profile}.");
        var reader = new Reader(data[(Magic.Length + 1)..], profile);
        try { return reader.Decode(); }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"Compact model at byte {data.Length - reader.Remaining}: {e.Message}", e);
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> input, ModelProfile profile)
    {
        private readonly AssemblyBuilder builder = new(profile);
        private ReadOnlySpan<byte> rest = input;
        internal int Remaining => rest.Length;

        internal CheckedModel Decode()
        {
            if (builder.Types.Owned)
            {
                int count = Count(rest.Length);
                for (int i = 0; i < count; i++)
                {
                    string owner = Name(), label = Name();
                    int n = Count(rest.Length / 3);
                    var fields = ImmutableArray.CreateBuilder<(string, string)>(n);
                    for (int j = 0; j < n; j++) fields.Add((Name(), Type()));
                    builder.Types.Declare(owner, label, fields.MoveToImmutable());
                }
            }
            if (builder.Types.Linked) Library();
            string last = "";
            int imports = Count(rest.Length);
            for (int i = 0; i < imports; i++)
            {
                string name = OrderedName(ref last);
                var inputs = Types();
                string output = Type();
                var effect = (Effect)Byte();
                if (!Enum.IsDefined(effect)) throw new InvalidDataException("Unknown host effect.");
                string? resource = null;
                ImmutableArray<string> groups = default;
                if (effect == Effect.Ordered)
                {
                    resource = Name();
                    int count = Count(16);
                    if (count != 0)
                    {
                        var entries = ImmutableArray.CreateBuilder<string>(count);
                        for (int j = 0; j < count; j++) entries.Add(Name());
                        groups = entries.MoveToImmutable();
                    }
                }
                builder.Import(new(name, inputs, output, effect, resource, groups));
            }
            last = "";
            // Each definition consumes at least one slot in the decoded model.
            int definitions = Count(CheckedModel.MaxSlots);
            for (int i = 0; i < definitions; i++)
            {
                string name = OrderedName(ref last);
                bool visible = Byte() switch
                {
                    0 => false, 1 => true, _ => throw new InvalidDataException("Expected private or exported visibility.")
                };
                builder.Entry(Body(name, visible));
            }
            if (!rest.IsEmpty) throw new InvalidDataException("Trailing compact data.");
            return builder.Build(canonical: true);
        }

        private void Library()
        {
            int descriptors = Count(rest.Length);
            for (int i = 0; i < descriptors; i++)
            {
                int length = Count(ModelTypes.MaxDescriptorLength);
                if (length > rest.Length || !Ascii.IsValid(rest[..length]))
                    throw new InvalidDataException("Invalid linked descriptor.");
                builder.Types.Descriptor(ModelTypes.DescriptorName(i), Encoding.ASCII.GetString(rest[..length]));
                rest = rest[length..];
            }
            int parts = Count(ScalarComposition.MaxParts);
            string last = "";
            for (int i = 0; i < parts; i++)
            {
                string name = OrderedName(ref last);
                int flags = Byte();
                if (flags > 3) throw new InvalidDataException("Unknown module flags.");
                string? input = (flags & 1) == 0 ? null : Pin();
                string? output = (flags & 2) == 0 ? null : Pin();
                var main = Body("main", false);
                int count = Count(builder.Types.Profile.SupportsLoops()
                    ? ScalarPlan.MaxStepFunctions : ScalarPlan.MaxFoldSteps);
                string prior = "";
                var steps = ImmutableArray.CreateBuilder<NamedPlan>(count);
                for (int j = 0; j < count; j++) steps.Add(Body(OrderedName(ref prior), false));
                builder.Part(name, input, output, main, steps.MoveToImmutable());
            }
            int entries = Count(ScalarComposition.MaxEntries);
            last = "";
            for (int i = 0; i < entries; i++)
            {
                string name = OrderedName(ref last);
                int count = Count(ScalarComposition.MaxCalls);
                var calls = ImmutableArray.CreateBuilder<string>(count);
                for (int j = 0; j < count; j++) calls.Add(Name());
                builder.Route(name, calls.MoveToImmutable());
            }
        }

        private string Pin()
        {
            if (rest.Length < 32) throw new InvalidDataException("Truncated module pin.");
            string value = Convert.ToHexStringLower(rest[..32]);
            rest = rest[32..];
            return value;
        }

        private NamedPlan Body(string name, bool visible)
        {
            var parameters = Types();
            builder.Begin(name, visible, parameters, Type());
            int slots = Count(Math.Min(rest.Length, CheckedModel.MaxSlots - parameters.Length));
            for (int j = 1; j <= slots; j++) Step(j + parameters.Length);
            return builder.End(Count(parameters.Length + slots), Refs(parameters.Length + slots));
        }

        private void Step(int id)
        {
            int tag = Byte(), code = tag & (builder.Types.Owned ? 127 : 31);
            var op = Vocabulary.Decode(code, builder.Types.Profile);
            string type = builder.Types.Owned ? Type() : builder.Types.Port((tag >> 5) & 3);
            if (op.TakesColumnPort) op = op.WithPort(builder.Types.Port(Count(builder.Types.PrimitiveCount - 1)));
            string? target = op.Named ? Name() : null;
            var effect = op.Loop ? (Effect)Byte() : Effect.Pure;
            if (!Enum.IsDefined(effect)) throw new InvalidDataException("Unknown loop effect.");
            string? resource = effect == Effect.Ordered ? Name() : null;
            if (op.Name == "BlockField")
                op = op with { Name = FormattableString.Invariant($"BlockField.{Count(int.MaxValue)}") };
            if (op.Name == "Field")
                op = op with { Name = FormattableString.Invariant($"Field.{Count(int.MaxValue)}") };
            int? literal = op.Name == "Const" ? Signed() : null;
            string? text = op.Name == "Text" ? Text(id) : null;
            var bytes = op.Name is "Bytes" or "Lines" ? Bytes(id) : null;
            var inputs = op.Kind == Form.Constant ? [] : Refs();
            int flags = 0;
            if ((tag & 128) != 0)
            {
                flags = Byte();
                if (flags is 0 or > 15) throw new InvalidDataException("Invalid obligation flags.");
            }
            var guards = (flags & Guards) != 0 ? Refs(signed: true) : [];
            var after = (flags & After) != 0 ? Refs() : [];
            if ((flags & Guards) != 0 && guards.IsEmpty || (flags & After) != 0 && after.IsEmpty)
                throw new InvalidDataException("Redundant empty obligation.");
            int? previous = (flags & Previous) != 0 ? Count(id - 1) : null;
            var join = (flags & Join) != 0 ? Refs(16) : default;
            builder.Add(id, type, op, target, literal, inputs, guards, after, previous, join, text, bytes, effect, resource);
        }

        private ByteConstant Bytes(int id)
        {
            int length = Count(TextConstants.MaxBodyBytes);
            if (length > rest.Length) throw new InvalidDataException($"Truncated byte constant at %{id}.");
            var value = new ByteConstant(rest[..length]);
            rest = rest[length..];
            return value;
        }

        private string Text(int id)
        {
            int length = Count(TextConstants.MaxBodyBytes);
            if (length > rest.Length) throw new InvalidDataException($"Truncated UTF-8 text at %{id}.");
            try
            {
                string value = Utf8.GetString(rest[..length]);
                rest = rest[length..];
                return value;
            }
            catch (DecoderFallbackException e)
            {
                rest = rest[e.Index..];
                throw new InvalidDataException($"Invalid UTF-8 text at %{id}.", e);
            }
        }

        private byte Byte()
        {
            if (rest.IsEmpty) throw new InvalidDataException("Truncated compact data.");
            byte value = rest[0];
            rest = rest[1..];
            return value;
        }

        private uint Integer()
        {
            uint value = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = Byte();
                if (shift == 28 && b > 15) throw new InvalidDataException("Integer exceeds 32 bits.");
                if (shift > 0 && b == 0) throw new InvalidDataException("Nonminimal integer.");
                value |= (uint)(b & 127) << shift;
                if (b < 128) return value;
            }
        }

        private int Signed()
        {
            uint bits = Integer();
            return (int)(bits >> 1) ^ -(int)(bits & 1);
        }

        private int Count(int limit)
        {
            uint n = Integer();
            return n <= limit ? (int)n : throw new InvalidDataException($"Number exceeds {limit}.");
        }

        private string Name()
        {
            int n = Byte();
            if (n is 0 or > 200 || n > rest.Length || !Ascii.IsValid(rest[..n]))
                throw new InvalidDataException("Invalid ASCII name length or data.");
            string name = Encoding.ASCII.GetString(rest[..n]);
            rest = rest[n..];
            return name;
        }

        private string OrderedName(ref string last)
        {
            string name = Name();
            if (StringComparer.Ordinal.Compare(last, name) >= 0)
                throw new InvalidDataException($"Duplicate or unordered name '{name}'.");
            return last = name;
        }

        private string Type() => builder.Types.Port(builder.Types.Owned ? Count(int.MaxValue) : Byte());

        private ImmutableArray<string> Types()
        {
            int count = Count(Math.Min(rest.Length, CheckedModel.MaxSlots));
            var types = ImmutableArray.CreateBuilder<string>(count);
            for (int i = 0; i < count; i++) types.Add(Type());
            return types.MoveToImmutable();
        }

        private ImmutableArray<int> Refs(int limit = int.MaxValue, bool signed = false)
        {
            int count = Count(Math.Min(limit, rest.Length));
            if (count == 0) return [];
            var values = ImmutableArray.CreateBuilder<int>(count);
            for (int i = 0; i < count; i++) values.Add(signed ? Signed() : Count(CheckedModel.MaxSlots));
            return values.MoveToImmutable();
        }
    }
}
