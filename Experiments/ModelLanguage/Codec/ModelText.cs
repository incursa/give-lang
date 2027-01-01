// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Monad.ModelLanguage;

/// <summary>Deterministic assembly for an explicitly selected checked profile.</summary>
public static class ModelText
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static string Header(ModelProfile profile) => profile switch
    {
        ModelProfile.CheckedEntries => "give.model.0 checked.entries.1",
        ModelProfile.OwnedEntries => "give.model.0 checked.owned.1",
        ModelProfile.LinkedEntries => "give.model.0 checked.linked.1",
        ModelProfile.TextEntries => "give.model.0 checked.text.1",
        ModelProfile.FormatEntries => "give.model.0 checked.format.1",
        ModelProfile.ViewEntries => "give.model.0 checked.views.1",
        ModelProfile.LoopEntries => "give.model.0 checked.loops.1",
        ModelProfile.BlockEntries => "give.model.0 checked.blocks.1",
        ModelProfile.RecordEntries => "give.model.0 checked.records.1",
        ModelProfile.PrimitiveEntries => "give.model.0 checked.primitives.1",
        ModelProfile.CharacterEntries => "give.model.0 checked.characters.1",
        ModelProfile.RecoveryEntries => "give.model.0 checked.recovery.1",
        ModelProfile.ByteEntries => "give.model.0 checked.bytes.1",
        ModelProfile.LineEntries => "give.model.0 checked.lines.1",
        ModelProfile.ColumnEntries => "give.model.0 checked.columns.1",
        ModelProfile.RangeEntries => "give.model.0 checked.ranges.1",
        ModelProfile.LengthEntries => "give.model.0 checked.lengths.1",
        ModelProfile.FoldEntries => "give.model.0 checked.folds.1",
        ModelProfile.StartEntries => "give.model.0 checked.starts.1",
        _ => throw new InvalidDataException("Unknown checked model profile.")
    };

    public static byte[] Write(CheckedModel model)
    {
        var text = new StringBuilder().Append(Header(model.Profile)).Append('\n');
        static string Slot(int id) => "%" + id.ToString(CultureInfo.InvariantCulture);
        static string Guard(int id) => (id < 0 ? "-" : "+") + Slot(Math.Abs(id));
        static string List(IEnumerable<string> values) => "(" + string.Join(", ", values) + ")";
        static string Slots(IEnumerable<int> values) => List(values.Select(Slot));
        foreach (var product in model.Types.Records)
        {
            var fields = product.Layout.Fields.Select(f => f.Name + ": " + model.Types.Label(product.FieldType(f)));
            text.Append("record ").Append(product.Name).Append(List(fields)).Append('\n');
        }
        foreach (string descriptor in model.Types.Descriptors)
            text.Append("type ").Append(model.Types.Label(descriptor)).Append(" = \"").Append(descriptor).Append("\"\n");
        if (model.Package.Library is { } library)
        {
            foreach (var (key, part) in library.Definitions.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                text.Append("\npart ").Append(key);
                if (part.InputModule != null) text.Append(" input \"").Append(part.InputModule).Append('"');
                if (part.OutputModule != null) text.Append(" output \"").Append(part.OutputModule).Append('"');
                text.Append("\n  main");
                Body(part.Plan.Body, scalar: true);
                foreach (var (step, plan) in part.Plan.Functions.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    text.Append("  step ").Append(step);
                    Body(plan, scalar: true);
                }
                text.Append("end\n");
            }
            foreach (var route in library.Entries.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
                text.Append("route ").Append(route.Name).Append(List(route.Calls)).Append('\n');
        }
        foreach (var import in model.Imports)
        {
            text.Append("import ").Append(import.Name).Append(List(import.Inputs.Select(model.Types.Label)))
                .Append(" -> ").Append(model.Types.Label(import.Output)).Append(' ')
                .Append(import.Effect switch { Effect.Pure => "pure", Effect.Read => "read", _ => "ordered" });
            if (import.Resource != null) text.Append(' ').Append(import.Resource);
            if (!import.Groups.IsDefault) text.Append(List(import.Groups));
            text.Append('\n');
        }
        var visible = model.Package.Exports.ToHashSet(StringComparer.Ordinal);
        foreach (var (name, plan) in model.Package.Definitions)
        {
            text.Append('\n').Append(visible.Contains(name) ? "export " : "private ").Append(name);
            Body(plan, scalar: false);
        }

        void Body(Plan plan, bool scalar)
        {
            string indent = scalar ? "  " : "";
            var parameters = plan.Steps.TakeWhile(s => s.Activity.Form == Form.Argument)
                .Select(s => Slot(s.Activity.Id) + ": " + model.Types.Label(s.Activity.Type));
            text.Append(List(parameters)).Append(" -> ")
                .Append(model.Types.Label(plan.Steps[plan.Result - 1].Activity.Type)).Append('\n');
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                if (a.Form == Form.Argument) continue;
                var op = Vocabulary.Operation(a.Name, model.Profile);
                text.Append(indent).Append("  ").Append(Slot(a.Id)).Append(": ").Append(model.Types.Label(a.Type))
                    .Append(" = ").Append(op.Spelling);
                if (a.Literal is int literal)
                    text.Append(' ').Append(literal.ToString(CultureInfo.InvariantCulture));
                else if (a.Name == "Lines" && a.Bytes is { } payload)
                {
                    text.Append('(');
                    bool first = true;
                    foreach (var line in LineConstants.Decode(payload))
                    {
                        if (!first) text.Append(", ");
                        WriteText(text, line, leadingSpace:false);
                        first = false;
                    }
                    text.Append(')');
                }
                else if (a.Bytes is { } octets)
                    text.Append(" \"").Append(Convert.ToHexStringLower(octets.ToArray())).Append('"');
                else if (a.Text is { } value)
                    WriteText(text, value);
                else
                {
                    if (op.TakesColumnPort) text.Append('.').Append(model.Types.Label(op.Target(a.Name)));
                    if (op.Named) text.Append(' ').Append(op.Target(a.Name));
                    if (op.Loop)
                    {
                        text.Append(a.Effect switch { Effect.Pure => " pure", Effect.Read => " read", _ => " ordered" });
                        if (a.Resource != null) text.Append(' ').Append(a.Resource);
                    }
                    if (op.Name == "BlockField") text.Append(' ').Append(a.Name.AsSpan(11));
                    if (op.Name == "Field")
                    {
                        // The scalar boundary uses a flat leaf index, even for
                        // nested inputs. Entry fields address direct members.
                        string index = a.Name[6..];
                        if (!scalar)
                        {
                            var layout = model.Types.Layout(plan.Steps[a.Inputs[0] - 1].Activity.Type);
                            int offset = int.Parse(index, CultureInfo.InvariantCulture);
                            index = layout.Fields.Single(f => f.Offset == offset).Name;
                        }
                        text.Append(' ').Append(index);
                    }
                    text.Append(Slots(a.Inputs));
                }
                if (!a.Guards.IsEmpty) text.Append(" when ").Append(List(a.Guards.Select(Guard)));
                if (!a.After.IsEmpty) text.Append(" after ").Append(Slots(a.After));
                if (step.Previous is int previous) text.Append(" previous ").Append(Slot(previous));
                if (!step.Predecessors.IsDefault) text.Append(" join ").Append(Slots(step.Predecessors));
                text.Append('\n');
            }
            text.Append(indent).Append("  result ").Append(Slot(plan.Result)).Append('\n');
            if (plan.Roots.Length > 1) text.Append(indent).Append("  complete ").Append(Slots(plan.Roots.Skip(1))).Append('\n');
            text.Append(indent).Append("end\n");
        }
        string listing = text.ToString();
        if (Utf8.GetByteCount(listing) > CheckedModel.MaxBytes) throw new InvalidDataException("Text exceeds the host byte array capacity.");
        return Utf8.GetBytes(listing);
    }

    // Use one JSON token per occurrence. Keep visible Unicode readable,
    // including supplementary scalars, without changing normalization.
    private static void WriteText(StringBuilder target, string value, bool leadingSpace = true)
    {
        if (leadingSpace) target.Append(' ');
        target.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': target.Append("\\\""); break;
                case '\\': target.Append("\\\\"); break;
                case '\n': target.Append("\\n"); break;
                case '\r': target.Append("\\r"); break;
                case '\t': target.Append("\\t"); break;
                default:
                    if (char.IsControl(c) || c is '\u2028' or '\u2029' or '\uFEFF')
                        target.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else target.Append(c);
                    break;
            }
        }
        target.Append('"');
    }

    public static CheckedModel Read(ReadOnlySpan<byte> data) => Read(data, ModelProfile.CheckedEntries);

    public static CheckedModel Read(ReadOnlySpan<byte> data, ModelProfile profile)
    {
        if (data.Length > CheckedModel.MaxBytes) throw new InvalidDataException("Text exceeds the host byte array capacity.");
        try { return new Parser(Utf8.GetString(data), profile).Parse(); }
        catch (DecoderFallbackException e) { throw new InvalidDataException($"Invalid UTF-8 model text at byte offset {e.Index}.", e); }
    }

    // A scanner over the bounded input. No unbounded token array or recursive grammar.
    private sealed class Parser(string source, ModelProfile profile)
    {
        private readonly AssemblyBuilder builder = new(profile);
        private int offset, line = 1;
        private string current = "";

        public CheckedModel Parse()
        {
            try
            {
                Advance();
                foreach (var token in Header(profile).Split(' ')) Expect(token);
                while (builder.Types.Owned && Eat("record"))
                {
                    string name = Word();
                    int dot = name.LastIndexOf('.');
                    if (dot <= 0) throw new InvalidDataException("A record requires its namespace.");
                    var fields = List(() =>
                    {
                        string key = Word();
                        Expect(":");
                        return (key, Type());
                    });
                    builder.Types.Declare(name[..dot], name[(dot + 1)..], fields);
                }
                if (builder.Types.Linked)
                {
                    while (Eat("type"))
                    {
                        string label = Word();
                        Expect("=");
                        builder.Types.Descriptor(label, Quoted());
                    }
                    while (Eat("part"))
                    {
                        string key = Word();
                        string? input = Eat("input") ? Quoted() : null;
                        string? output = Eat("output") ? Quoted() : null;
                        Expect("main");
                        var main = Body("main", false, true);
                        var steps = ImmutableArray.CreateBuilder<NamedPlan>();
                        while (Eat("step"))
                        {
                            int limit = profile.SupportsLoops() ? ScalarPlan.MaxStepFunctions : ScalarPlan.MaxFoldSteps;
                            if (steps.Count == limit) throw new InvalidDataException($"Exceeded {limit} steps.");
                            steps.Add(Body(StepName(), false, true));
                        }
                        Expect("end");
                        builder.Part(key, input, output, main, steps.DrainToImmutable());
                    }
                    while (Eat("route")) builder.Route(Word(), List(Word, ScalarComposition.MaxCalls));
                }
                while (Eat("import"))
                {
                    string name = Word();
                    var inputs = List(Type);
                    Expect("->");
                    string output = Type();
                    var effect = Word() switch
                    {
                        "pure" => Effect.Pure, "read" => Effect.Read, "ordered" => Effect.Ordered,
                        _ => throw new InvalidDataException("Expected pure, read or ordered.")
                    };
                    string? resource = effect == Effect.Ordered ? Word() : null;
                    ImmutableArray<string> groups = current == "(" ? List(Word, 16) : default;
                    builder.Import(new(name, inputs, output, effect, resource, groups));
                }
                while (current != "")
                {
                    bool visible = Eat("export");
                    if (!visible) Expect("private");
                    builder.Entry(Body(Word(), visible, false));
                }
                return builder.Build();
            }
            catch (InvalidDataException e) { throw new InvalidDataException($"Model text at line {line}: {e.Message}", e); }
        }

        private NamedPlan Body(string name, bool visible, bool scalar)
        {
            int slot = 0;
            var parameters = List(() =>
            {
                if (Slot() != ++slot) throw new InvalidDataException($"Expected parameter %{slot}.");
                Expect(":");
                return Type();
            });
            Expect("->");
            builder.Begin(name, visible, parameters, Type());
            while (current == "%")
            {
                int id = Slot();
                Expect(":");
                string type = Type();
                Expect("=");
                var op = Vocabulary.Parse(Word(), builder.Types);
                if (op.Name == "BlockField")
                {
                    int index = Integer();
                    if (index < 0) throw new InvalidDataException("Expected a block field index.");
                    op = op with { Name = FormattableString.Invariant($"BlockField.{index}") };
                }
                if (scalar && op.Name == "Field")
                {
                    int index = Integer();
                    if (index < 0) throw new InvalidDataException("Expected a scalar leaf index.");
                    op = op with { Name = FormattableString.Invariant($"Field.{index}") };
                }
                string? target = scalar && (op.Loop || op.Name is "Fold" or "FoldBytes") ? StepName() :
                    op.Named || op.Name == "Field" ? Word() : null;
                Effect effect = op.Loop ? Word() switch
                {
                    "pure" => Effect.Pure, "read" => Effect.Read, "ordered" => Effect.Ordered,
                    _ => throw new InvalidDataException("Expected a loop effect.")
                } : Effect.Pure;
                string? resource = effect == Effect.Ordered ? Word() : null;
                int? literal = op.Name == "Const" ? Integer() : null;
                string? text = op.Name == "Text" ? Text(id) : null;
                var bytes = op.Name switch
                {
                    "Bytes" => Bytes(id),
                    "Lines" => LineConstants.Encode(List(() => Text(id), LineConstants.MaxItems)),
                    _ => null
                };
                var inputs = op.Kind == Form.Constant ? [] : List(Slot);
                var guards = Eat("when") ? List(Guard) : [];
                var after = Eat("after") ? List(Slot) : [];
                int? previous = Eat("previous") ? Slot() : null;
                var join = Eat("join") ? List(Slot, 16) : default;
                builder.Add(id, type, op, target, literal, inputs, guards, after, previous, join, text, bytes, effect, resource);
            }
            Expect("result");
            int result = Slot();
            var complete = Eat("complete") ? List(Slot) : [];
            Expect("end");
            return builder.End(result, complete);
        }

        private ByteConstant Bytes(int slot)
        {
            if (!current.StartsWith('"') || current.Length > 2 * TextConstants.MaxBodyBytes + 2)
                throw new InvalidDataException($"Expected quoted hex pairs at %{slot}.");
            ByteConstant value;
            try { value = new(Convert.FromHexString(current.AsSpan(1, current.Length - 2))); }
            catch (FormatException e) { throw new InvalidDataException($"Invalid byte constant at %{slot}.", e); }
            Advance();
            return value;
        }

        private string Text(int slot)
        {
            if (!current.StartsWith('"')) throw new InvalidDataException($"Expected a quoted string at %{slot}.");
            string value;
            try { value = JsonSerializer.Deserialize<string>(current)!; }
            catch (JsonException e) { throw new InvalidDataException($"Invalid JSON escape or Unicode at %{slot}.", e); }
            Advance();
            return value;
        }

        private string Quoted()
        {
            if (current.Length < 2 || current[0] != '"') throw new InvalidDataException("Expected a quoted descriptor or pin.");
            string value = current[1..^1];
            Advance();
            return value;
        }

        private void Advance()
        {
            while (offset < source.Length)
            {
                char c = source[offset];
                if (c == '#')
                {
                    while (offset < source.Length && source[offset] is not ('\r' or '\n')) offset++;
                    continue;
                }
                if (c is not (' ' or '\t' or '\n' or '\r')) break;
                if (c == '\n') line++;
                offset++;
            }
            int start = offset;
            if (builder.Types.Linked && offset < source.Length && source[offset] == '"')
            {
                bool strings = profile.SupportsText();
                long limit = strings ? 6 * TextConstants.MaxBodyBytes : ModelTypes.MaxDescriptorLength;
                offset++;
                while (offset < source.Length && source[offset] != '"')
                {
                    if (strings && source[offset] == '\\' && offset + 1 < source.Length) offset++;
                    if (++offset - start > limit + 1)
                        throw new InvalidDataException("Quoted token too long.");
                }
                if (offset == source.Length) throw new InvalidDataException("Unterminated quoted token.");
                current = source[start..++offset];
                return;
            }
            while (offset < source.Length && (char.IsAsciiLetterOrDigit(source[offset]) || source[offset] is '_' or '.'))
                if (++offset - start > (builder.Types.Owned ? 401 : 200))
                    throw new InvalidDataException("Token exceeds the profile limit.");
            if (offset == start && offset < source.Length)
            {
                if (source[offset] == '-' && offset + 1 < source.Length && source[offset + 1] == '>') offset++;
                offset++;
            }
            current = source[start..offset];
        }

        private bool Eat(string token)
        {
            if (current != token) return false;
            Advance();
            return true;
        }

        private void Expect(string token)
        {
            if (!Eat(token)) throw new InvalidDataException($"Expected '{token}', got '{current}'.");
        }

        private string Word()
        {
            string word = current;
            if (word.Length == 0 || !(char.IsAsciiLetter(word[0]) || word[0] == '_'))
                throw new InvalidDataException($"Expected identifier, got '{current}'.");
            Advance();
            return word;
        }

        // ScalarPlan step keys can start with a digit, unlike entry names.
        private string StepName()
        {
            string word = current;
            if (word.Length is < 1 or > 200 || !word.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new InvalidDataException("Expected a scalar step name.");
            Advance();
            return word;
        }

        private string Type() => builder.Types.Parse(Word());

        private int Integer()
        {
            bool negative = Eat("-");
            string token = negative ? "-" + current : current;
            if (!int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n))
                throw new InvalidDataException($"Expected signed i32, got '{token}'.");
            Advance();
            return n;
        }

        private int Slot()
        {
            Expect("%");
            int value = Integer();
            return value > 0 ? value : throw new InvalidDataException("Expected a positive slot number.");
        }

        private int Guard()
        {
            if (Eat("+")) return Slot();
            Expect("-");
            return -Slot();
        }

        private ImmutableArray<T> List<T>(Func<T> parse, int limit = int.MaxValue)
        {
            Expect("(");
            if (Eat(")")) return [];
            var items = ImmutableArray.CreateBuilder<T>();
            do
            {
                if (items.Count == limit) throw new InvalidDataException($"List exceeds {limit} items.");
                items.Add(parse());
            } while (Eat(","));
            Expect(")");
            return items.DrainToImmutable();
        }
    }
}
