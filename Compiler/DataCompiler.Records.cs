// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using System.Collections.Immutable;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    /// <summary>Fields of an implicit owned-scalar result or option.
    /// A user declaration with the same spelling takes precedence.</summary>
    public static TypeDeclarationSyntax? ScalarOutcome(string name) =>
        Analysis.ScalarOutcomes.GetValueOrDefault(name);

    /// <summary>Candidate fields of an implicit record outcome. Use only for
    /// a verified binding. A declared name can disable this outcome.</summary>
    public static TypeDeclarationSyntax? RecordOutcome(TypeDeclarationSyntax payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Kind != DeclarationKind.Record) return null;
        static SyntaxToken Token(string text) => new(TokenKind.Identifier, text, default, []);
        static FieldSyntax Field(string type, string name) => new(Token(type), Token(name), default);
        return new(Token(payload.Name.Text + "Result"), null, default)
        {
            Kind = DeclarationKind.Record,
            Fields = [Field("int", "ok"), Field("int", "error"), Field(payload.Name.Text, "value")]
        };
    }

    private sealed partial class Analysis
    {
        private int RecordLeaves => OriginalLayout ? RecordLayout.OriginalLeaves : RecordLayout.MaxLeaves;
        private int RecordDepth => OriginalLayout ? RecordLayout.OriginalDepth : RecordLayout.MaxDepth;
        private readonly Dictionary<string, TypeDeclarationSyntax> records = new(StringComparer.Ordinal);

        private readonly Dictionary<string, string> recordResults = new(StringComparer.Ordinal);

        private readonly HashSet<string> primitiveProducts = new(StringComparer.Ordinal);

        private bool IsResult(string name) => recordResults.ContainsKey(name) ||
            primitiveProducts.Contains(name) && name.EndsWith("Result", StringComparison.Ordinal) ||
            name is "BoolResult" or "IntResult" or "LongResult" or "BytesResult" or "TextResult" or "LinesResult";

        private bool IsOption(string name) =>
            primitiveProducts.Contains(name) && name.EndsWith("Option", StringComparison.Ordinal) ||
            name is "BoolOption" or "IntOption" or "LongOption" or "BytesOption" or "TextOption" or "LinesOption";

        // Result products participate in the ordinary field, helper, and
        // choice rules. Only Attempt can create one.
        public static readonly ImmutableDictionary<string, TypeDeclarationSyntax> ScalarOutcomes =
            Enum.GetValues<TextKind>().Where(k => OwnedScalar(k))
                .SelectMany(k => new[] { Outcome(k, true), Outcome(k, false) })
                .ToImmutableDictionary(t => t.Name.Text, StringComparer.Ordinal);

        private static TypeDeclarationSyntax Outcome(TextKind kind, bool optional)
        {
            static SyntaxToken Token(string text) => new(TokenKind.Identifier, text, default, []);
            static FieldSyntax Field(string type, string name) => new(Token(type), Token(name), default);
            var payload = Field((Extended(kind) ? "#" : "") + Name(kind), "value");
            return new(Token(kind + (optional ? "Option" : "Result")), null, default)
            {
                Kind = DeclarationKind.Record,
                Fields = optional ? [Field("int", "hasValue"), payload] :
                    [Field("int", "ok"), Field("int", "error"), payload]
            };
        }

        private void DeclareResults()
        {
            foreach (var kind in new[] { TextKind.Bool, TextKind.Int, TextKind.Long, TextKind.Bytes, TextKind.Text, TextKind.Lines })
            {
                records.Add(kind + "Option", ScalarOutcomes[kind + "Option"]);
                records.Add(kind + "Result", ScalarOutcomes[kind + "Result"]);
            }
        }

        private void DeclareRecord(TypeDeclarationSyntax type)
        {
            if (type.Name.Text == "Self")
            {
                Error("GV2014", type.Name.Span, "Self is reserved for the concrete receiver of an operation.");
                return;
            }
            if (type.IsUnion && OriginalLayout)
                Error("GV2134", type.Name.Span, "Closed unions require the current Give compiler.");
            if (type.Kind == DeclarationKind.Nominal ||
                (type.Fields.IsEmpty && type.BaseType == null && type.Methods.IsEmpty) || type.Fields.Length > RecordLeaves || IsOperation(type.Name.Text))
            {
                string message = type.Fields.Length > RecordLeaves && arrays.TryGetValue(type.Name.Text, out var array)
                    ? $"The array of {array.Element} needs {array.Width} storage columns including length and validation. The limit is {RecordLeaves}."
                    : type.Fields.Length > RecordLeaves
                        ? $"Expected at most {RecordLeaves} scalar fields."
                        : "Expected a fresh aggregate. A fieldless contract needs a typed operation or a parent.";
                Error("GV2004", type.Name.Span, message);
                return;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in type.Fields)
            {
                if (!names.Add(field.Name.Text))
                    Error("GV2004", field.Name.Span, $"Duplicate field '{field.Name.Text}'.");
            }
            records.Add(type.Name.Text, type);
        }

        // Existing type and function names win. The payload has no raw
        // constructor and field extraction gates it on the success tag.
        private void DeclareRecordResults(CompilationUnitSyntax root)
        {
            var functions = root.Functions.Select(fn => fn.Name.Text).ToHashSet(StringComparer.Ordinal);
            IEnumerable<TypeDeclarationSyntax> payloads = root.Types;
            if (importedRecordTypes != null)
                payloads = payloads.Concat(importedRecordTypes.Values.Select(e => e.Type));
            foreach (var type in payloads)
            {
                string payload = type.Name.Text;
                string name = payload + "Result";
                if (type.Kind != DeclarationKind.Record || IsOperation(name) || functions.Contains(name) ||
                    this.functions.ContainsKey(name)) continue;
                records.Add(name, RecordOutcome(type)!);
                recordResults.Add(name, payload);
                if (recordSpelling.TryGetValue(payload, out var display))
                    recordSpelling.Add(name, $"Result<{display}>");
            }
            // Existing declarations win over product names introduced with
            // this source capability, including a user-defined BitResult.
            foreach (var kind in Enum.GetValues<TextKind>().Where(kind => Extended(kind)))
            {
                foreach (bool optional in new[] { false, true })
                {
                    string name = kind + (optional ? "Option" : "Result");
                    if (IsOperation(name) || functions.Contains(name) || this.functions.ContainsKey(name)) continue;
                    records.Add(name, ScalarOutcomes[name]);
                    primitiveProducts.Add(name);
                }
            }
        }

        private void CheckInterfaces()
        {
            ResolveContracts();
            CheckLayouts();
            foreach (var source in records.Values)
            {
                if (source.EqualityField is { } key &&
                    (OriginalLayout || source.Kind != DeclarationKind.Record || source.TypeParameter != null ||
                     source.BaseType != null || source.Fields is not [{ IsPrivate: false } field] ||
                     field.Name.Text != key.Text || !EqualityScalar(TypeOf(field.Type))))
                    Error("GV2131", key.Span, "Declare equality on the sole visible numeric, bit, char, bool or text field of a concrete Give record.");
                else if (source.OrdinalField is { } ordinal &&
                    (source.EqualityField?.Text != ordinal.Text || TypeOf(source.Fields[0].Type) is not { } kind ||
                     !LosslessInt(Name(kind))))
                    Error("GV2132", ordinal.Span, "An ordinal needs the equality field to fit int over its entire type. Use bit, char, sbyte, byte, short, ushort or int.");
            }
            // Layout recovery caches placeholder widths for invalid types.
            // Snapshot validation before later body diagnostics accumulate.
            recordLayoutsVerified = errors.Count == 0;
            foreach (var source in records.Values)
            {
                var claims = new HashSet<string>(StringComparer.Ordinal);
                foreach (var token in source.Interfaces)
                {
                    if (source.Kind != DeclarationKind.Record || !claims.Add(token.Text) ||
                        !records.TryGetValue(token.Text, out var target) || target.Kind is not (DeclarationKind.Interface or DeclarationKind.Shape))
                        Error("MS3053", token.Span, "Only records may implement a shape or interface, once per contract.");
                    else if (!Provides(source, target))
                        Error("MS3054", token.Span, $"Fields do not implement '{token.Text}'.");
                }
            }
        }

        // A field's ordinal identifies its constructor argument. Its offset
        // identifies the first leaf of that argument in the lowered product.
        // A missing kind is only possible during recovery from a bad layout.
        private readonly record struct BoundField(string Name, TextKind? Kind, string? Product, int Offset,
            bool CheckedPayload = false)
        {
            public Value Project(Value source, TextSpan span, Context scope, EmitValue emit) =>
                emit(CheckedPayload ? "ResultPayload" : "Field", Kind, [source.Slot], span, scope,
                    literal: Offset, resource: Product) with { Product = Product };
        }

        // Keep the fields of result and option wrappers available to the
        // binder without admitting those wrappers as ordinary record state.
        private bool recordLayoutsVerified;
        private readonly Dictionary<string, BoundField[]> boundFields = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (int Width, int Depth)> layouts = new(StringComparer.Ordinal);
        private bool Nested(string type) => layouts.TryGetValue(type, out var l) && l.Depth > 1;

        // A short chain of repeated record fields can describe a tree larger
        // than a CLR string. Measure that tree once per declaration before
        // allocating flattened leaf vectors or generating column records.
        private const int MaxDescriptorChars = 0x3FFFFFDF;

        private void CheckLayouts()
        {
            // Every expanded node keeps its own descriptor and leaf references.
            // Count those bytes before materializing a shared declaration tree.
            long available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            var sizes = new Dictionary<string, (int Chars, long Bytes)>(StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in records.Values)
            {
                string name = type.Name.Text;
                if (!IsOption(name) && !IsResult(name))
                {
                    LayoutOf(type);
                    continue;
                }
                // A synthesized outcome has scalar tags followed by its
                // payload. Only storing the wrapper costs another level.
                string? payload = recordResults.GetValueOrDefault(name);
                boundFields[name] = [.. type.Fields.Select((field, i) =>
                    payload != null && i == type.Fields.Length - 1
                        ? new BoundField(field.Name.Text, TextKind.Record, payload, i, CheckedPayload: true)
                        : new BoundField(field.Name.Text, GiveTypes[GiveTypeNames.Spelling(field.Type.Text)], null, i))];
            }

            // Cache depth as well as width so declaration order cannot bypass a limit.
            (int Width, int Depth) LayoutOf(TypeDeclarationSyntax type)
            {
                var name = type.Name.Text;
                if (layouts.TryGetValue(name, out var layout)) return layout;
                if (visiting.Count >= RecordDepth || !visiting.Add(name))
                {
                    Error("GV2004", type.Name.Span, $"Expected an acyclic record layout of depth at most {RecordDepth}.");
                    return (1, 1);
                }
                int depth = 1;
                long width = 0, chars = name.Length, bytes = 0;
                var fields = new BoundField[type.Fields.Length];
                foreach (var (i, field) in type.Fields.Index())
                {
                    var child = field.Type.Text;
                    chars += field.Name.Text.Length + 2L;
                    int offset = (int)Math.Min(RecordLeaves, width);
                    if (child is "bool" or "int" or "long" or "bytes" or "text" or "lines" ||
                        GiveTypeNames.Extended(child) && !records.ContainsKey(child))
                    {
                        UsesPrimitives |= GiveTypeNames.Extended(child);
                        var kind = GiveTypes[GiveTypeNames.Spelling(child)];
                        fields[i] = new(field.Name.Text, kind, null, offset);
                        chars += Name(kind).Length;
                        width++;
                    }
                    else if (type.IsUnion && !records.ContainsKey(child))
                        Error("GV2134", field.Type.Span, "Expected an owned value in a union alternative.");
                    else if (type.Kind == DeclarationKind.Record && records.TryGetValue(child, out var inner) &&
                        inner.Kind == DeclarationKind.Record && !IsOption(child) && !IsResult(child))
                    {
                        var nested = LayoutOf(inner);
                        fields[i] = new(field.Name.Text, TextKind.Record, child, offset);
                        var size = sizes.GetValueOrDefault(child);
                        chars += size.Chars + 2L;
                        bytes += Math.Min(available - bytes, size.Bytes);
                        width += nested.Width;
                        depth = Math.Max(depth, nested.Depth + 1);
                    }
                    else
                        Error("GV2004", field.Type.Span, "Expected an owned scalar or a concrete record inside a record.");
                }
                visiting.Remove(name);
                boundFields[name] = fields;
                int length = (int)Math.Min(MaxDescriptorChars, chars);
                long storage = (length + 7L) * sizeof(char) + Math.Min(RecordLeaves, width) * IntPtr.Size;
                bytes += Math.Min(available - bytes, storage);
                sizes[name] = (length, bytes);
                if (chars + "record.".Length > MaxDescriptorChars)
                    Error("GV2004", type.Name.Span, "The expanded record descriptor cannot fit in a host string.");
                else if (bytes >= available)
                    Error("GV2004", type.Name.Span, "The expanded record layout exceeds the host memory budget.");
                else if (depth > RecordDepth)
                    Error("GV2004", type.Name.Span, $"Record nesting exceeds {RecordDepth} levels.");
                else if (width > RecordLeaves)
                    Error("GV2004", type.Name.Span, $"A record may contain up to {RecordLeaves} scalar leaves.");
                return layouts[name] = ((int)Math.Min(RecordLeaves, width), Math.Min(RecordDepth, depth));
            }
        }

        private static bool Provides(TypeDeclarationSyntax source, TypeDeclarationSyntax target) =>
            target.Fields.All(field => source.Fields.Any(f =>
                f.Name.Text == field.Name.Text && f.Type.Text == field.Type.Text));

        // After helper expansion, each record slot is a tuple of scalar producers.
        // Project a field without demanding its siblings. Serial dependencies
        // on a whole record still wait for all of its fields.
        private static string Layout(IEnumerable<TextKind> fields) => "state." + string.Join('.', fields.Select(Name));

        private TextKind[] LeafKinds(string type)
        {
            var kinds = new TextKind[layouts[type].Width];
            Fill(type, 0);
            return kinds;

            void Fill(string name, int start)
            {
                foreach (var field in boundFields[name])
                {
                    int offset = start + field.Offset;
                    if (field.Product is { } child) Fill(child, offset);
                    else kinds[offset] = field.Kind!.Value;
                }
            }
        }

        private string DescribeRecord(string name, IReadOnlyDictionary<string, string>? owners = null)
        {
            // A result wrapper belongs to its payload's unit. A projection
            // carries the child's complete port across the private edge.
            string Origin(string type) => owners == null ? "" :
                "@unit." + owners.GetValueOrDefault(recordResults.GetValueOrDefault(type, type), buildOwner);

            string Field(string parent, BoundField field)
            {
                if (field.Product is not { } child) return Name(field.Kind!.Value);
                var product = Product(child);
                if (owners == null) return "(" + product + ")";
                return RecordLayout.NestedField("record." + product + Origin(child), Origin(parent));
            }

            string Product(string type) => type + string.Concat(boundFields[type].Select(f =>
                "." + f.Name + "." + Field(type, f)));
            return "record." + Product(name);
        }

        // Track aliases which are just nested slices of the input snapshot.
        // Anything except projection may require a complete product, including
        // completion edges, validation, recovery or a whole-value publication.
        private bool[] InputDemand(DataGraph graph, int width)
        {
            var needed = new bool[width];
            var slices = new Dictionary<int, (int Offset, int Width)> { [1] = (0, width) };
            void Whole(int id)
            {
                if (slices.TryGetValue(id, out var slice))
                    needed.AsSpan(slice.Offset, slice.Width).Fill(true);
            }
            foreach (var node in graph.Nodes)
            {
                foreach (int predecessor in node.After) Whole(predecessor);
                if (node.Op == "Field" && slices.TryGetValue(node.Inputs[0], out var source))
                {
                    int offset = source.Offset + node.Literal!.Value;
                    if (node.Kind == TextKind.Record && node.Resource is { } type)
                        slices[node.Id] = (offset, layouts[type].Width);
                    else if (node.Kind == TextKind.Record) Whole(node.Inputs[0]);
                    else needed[offset] = true;
                }
                else foreach (int input in node.Inputs) Whole(input);
            }
            Whole(graph.Result);
            return needed;
        }

        // Retry scalar values, including their Result and Option wrappers,
        // only after ordinary projection exhausts the body. Keep the original
        // publication and the exact layout of every plan that already fit.
        private DataGraph ProjectEntry(DataGraph graph, string? publish, string? receive)
        {
            try { return ProjectFields(graph, publish: publish, receive: receive); }
            catch (RecordCapacityException) when (!OriginalLayout && receive == null &&
                (publish == null || IsOption(publish) || IsResult(publish) && !recordResults.ContainsKey(publish)))
            {
                var selections = SelectedFields(graph);
                if (selections == null) throw;
                return ProjectFields(graph, publish: publish, selections: selections);
            }
        }

        // A scalar field read needs that offset in both possible rows.
        // Translate a nested field offset back into its containing row.
        // Completion edges, recovery and other uses need the whole value.
        private static Dictionary<int, int[]>? SelectedFields(DataGraph graph)
        {
            var fields = new Dictionary<int, SortedSet<int>>();
            foreach (var node in graph.Nodes)
                if (node.Kind == TextKind.Record && (node.Op == "Select" ||
                    node.Op == "Field" && node.Resource != null && fields.ContainsKey(node.Inputs[0])))
                    fields.Add(node.Id, []);
            fields.Remove(graph.Result);
            int count = 0;
            void Need(int id, int offset)
            {
                if (fields.TryGetValue(id, out var offsets) && offsets.Add(offset) &&
                    graph.Nodes[id - 1].Op == "Select") count++;
            }

            for (int i = graph.Nodes.Length - 1; i >= 0 && fields.Count != 0; i--)
            {
                var node = graph.Nodes[i];
                foreach (int prior in node.After) fields.Remove(prior);
                if (node.Op == "Field" && node.Kind != TextKind.Record)
                    Need(node.Inputs[0], node.Literal!.Value);
                else if (fields.TryGetValue(node.Id, out var offsets))
                    foreach (int offset in offsets)
                    {
                        if (node.Op == "Field") Need(node.Inputs[0], node.Literal!.Value + offset);
                        else
                        {
                            Need(node.Inputs[1], offset);
                            Need(node.Inputs[2], offset);
                        }
                    }
                else foreach (int input in node.Inputs) fields.Remove(input);
                // Count only selections. A nested field can reuse a cell.
                // Stop once the selections alone would exhaust the plan.
                if (count > MaxSteps) return null;
            }
            return fields.Count == 0 ? null : fields.ToDictionary(p => p.Key, p => p.Value.ToArray());
        }

        private DataGraph ProjectFields(DataGraph graph, Definition? step = null, string? publish = null,
            string? receive = null, Dictionary<int, int[]>? selections = null)
        {
            if (!graph.Nodes.Any(n => n.Kind == TextKind.Record)) return graph;
            var nodes = ImmutableArray.CreateBuilder<DataNode>();
            var slots = new int[graph.Nodes.Length + 1][];
            int Scalar(int id) => slots[id].Single();
            int Leaf(int id, int index) => selections != null && selections.TryGetValue(id, out var offsets)
                ? slots[id][Array.BinarySearch(offsets, index)] : slots[id][index];
            // Synthesized only when a row count observes a constructor. Keep
            // the same signed branch and prerequisite edges as the product.
            Dictionary<(int Source, int Offset, int Depth), int>? ready = null;
            int Ready(int id, int offset = 0, int depth = 0)
            {
                ready ??= [];
                if (ready.TryGetValue((id, offset, depth), out var prior)) return prior;
                var source = graph.Nodes[id - 1];
                int Forward(int input) => Ready(input, offset, depth);
                int emit;
                switch (source.Op)
                {
                    case "Parameter":
                    case "Record" when depth == 0:
                        emit = Marker("Const", []);
                        break;
                    case "Record":
                        // A nested field has a flat offset. An outer record and
                        // its first child can have the very same first leaf.
                        int delta = offset;
                        int child = 0;
                        foreach (var input in source.Inputs)
                        {
                            int width = slots[input].Length;
                            if (delta < width) { child = input; break; }
                            delta -= width;
                        }
                        if (child == 0 || graph.Nodes[child - 1].Kind != TextKind.Record)
                            throw new InvalidDataException("Invalid nested row projection.");
                        emit = Marker("Copy", [Ready(child, delta, depth - 1)]);
                        break;
                    case "Field" when source.Resource != null:
                        emit = Marker("Copy", [Ready(source.Inputs[0], offset + source.Literal!.Value, depth + 1)]);
                        break;
                    case "Copy":
                        emit = Marker("Copy", [Forward(source.Inputs[0])]);
                        break;
                    case "Select":
                        emit = Marker("Select", [Scalar(source.Inputs[0]), Forward(source.Inputs[1]), Forward(source.Inputs[2])]);
                        break;
                    case "Recover" or "Fold" or "FoldBytes" or "ResultPayload":
                        // Recovery, fold and whole-result extraction already
                        // settle a complete product before any projection.
                        emit = Marker("Const", [], slots[id][offset]);
                        break;
                    default:
                        throw new InvalidDataException("Unsupported record prerequisite.");
                }
                return ready[(id, offset, depth)] = emit;

                int Marker(string op, ImmutableArray<int> inputs, int required = 0)
                {
                    ImmutableArray<int> tests = [.. source.Guards.Select(g => Math.Sign(g) * Scalar(Math.Abs(g)))];
                    ImmutableArray<int> prior = [.. source.After.SelectMany(i => slots[i]).Distinct()];
                    if (required != 0) prior = prior.Add(required);
                    if (op == "Copy" && prior.IsEmpty && nodes[inputs[0] - 1].Guards.SequenceEqual(tests)) return inputs[0];
                    if (nodes.Count == MaxSteps) throw new RecordCapacityException("Record expansion exceeds 256 slots.");
                    nodes.Add(new(nodes.Count + 1, op, TextKind.Int, inputs, source.Span)
                    {
                        Literal = op == "Const" ? 1 : null, Guards = tests, After = prior, CallSites = source.CallSites
                    });
                    return nodes.Count;
                }
            }

            bool productStep = step?.Result == TextKind.Record && step.Step == null;
            int prefix = productStep ? 2 : receive != null ? 1 : 0;
            if (prefix != 0)
            {
                // Project a single snapshot. Only fold steps carry an index
                // argument and use a private positional state descriptor.
                var kinds = LeafKinds(receive ?? step!.ResultProduct!);
                nodes.Add(graph.Nodes[0] with { Resource = receive == null ? Layout(kinds) : DescribeRecord(receive) });
                if (productStep)
                {
                    nodes.Add(graph.Nodes[1]);
                    slots[2] = [2];
                }
                var demand = receive != null && !OriginalLayout ? InputDemand(graph, kinds.Length) : null;
                slots[1] = new int[kinds.Length];
                for (int i = 0; i < kinds.Length; i++)
                {
                    if (demand != null && !demand[i]) continue;
                    if (nodes.Count == MaxSteps) throw new RecordCapacityException("Record input exceeds 256 slots.");
                    nodes.Add(new(nodes.Count + 1, "Field." + i, kinds[i], [1], graph.Nodes[0].Span));
                    slots[1][i] = nodes.Count;
                }
            }
            foreach (var n in graph.Nodes.Skip(prefix))
            {
                ImmutableArray<int> guards = [.. n.Guards.Select(g => Math.Sign(g) * Scalar(Math.Abs(g)))];
                ImmutableArray<int> after = [.. n.After.SelectMany(id => slots[id]).Distinct()];
                int Add(string operation, TextKind kind, ImmutableArray<int> inputs, int? literal = null, string? layout = null)
                {
                    // A forwarded field may reuse an immutable cell if reaching
                    // the producer already enforces exactly the same gates. Never
                    // cross a guard or reorder a serial or contract predecessor.
                    if (operation == "Copy")
                    {
                        var producer = nodes[inputs[0] - 1];
                        if (producer.Guards.SequenceEqual(guards) &&
                            (after.IsEmpty || producer.After.SequenceEqual(after)))
                            return producer.Id;
                    }
                    if (nodes.Count == MaxSteps)
                        throw new RecordCapacityException("Record expansion exceeds 256 slots.");
                    nodes.Add(n with { Id = nodes.Count + 1, Op = operation, Kind = kind,
                        Inputs = inputs, Literal = literal, Resource = layout ?? n.Resource, Guards = guards, After = after });
                    return nodes.Count;
                }

                int Pack(int id)
                {
                    var fields = slots[id];
                    return Add("Pack", TextKind.Record, [.. fields], layout: Layout(fields.Select(f => nodes[f - 1].Kind)));
                }

                if (n.Op == "Parameter" && n.Id == 1 && step?.Step is { Product: true })
                    slots[n.Id] = [Add("Parameter", TextKind.Record, [], n.Literal, step.ParameterProduct(0))];
                else if (n.Op == "BlockState")
                {
                    var fields = n.Inputs.Select(Scalar).ToArray();
                    string layout = "locals." + string.Join('.', fields.Select(f => Name(nodes[f - 1].Kind)));
                    slots[n.Id] = [Add(n.Op, n.Kind, [.. fields], layout: layout)];
                }
                else if (n.Op == "BlockResult" || Iteration.IsOperation(n.Op))
                    slots[n.Id] = [Add(n.Op, n.Kind, [.. n.Inputs.Select(Scalar)])];
                else if (n.Op == "RecordReady")
                    slots[n.Id] = [Add("Copy", TextKind.Int, [Ready(n.Inputs[0])])];
                else if (n.Op == "CaptureRecord")
                {
                    // One demand for the complete tuple establishes the tag.
                    // A failed attempt exposes neither a prefix nor an unchecked
                    // default record, including through a serial join.
                    int source = n.Inputs[0];
                    int code = Add("RecordError", TextKind.Int, [Pack(source)]);
                    int ok = Add("Less", TextKind.Int, [code, Add("Const", TextKind.Int, [], 1)]);
                    slots[n.Id] = [ok, code, .. slots[source].Select(id =>
                        Add("OptionalValue", nodes[id - 1].Kind, [ok, id]))];
                }
                else if (n.Op == "Recover" && n.Kind == TextKind.Record)
                {
                    int first = Pack(n.Inputs[0]), second = Pack(n.Inputs[1]);
                    int chosen = Add("RecoverRecord", TextKind.Record, [first, second], layout: nodes[first - 1].Resource);
                    slots[n.Id] = slots[n.Inputs[0]].Select((id, i) =>
                        Add("Field." + i, nodes[id - 1].Kind, [chosen])).ToArray();
                }
                else if (n.Op == "Field" && n.Kind == TextKind.Record && n.Resource is { } nested)
                {
                    int start = n.Literal!.Value;
                    int CopyLeaf(int id) => id == 0 ? 0 : Add("Copy", nodes[id - 1].Kind, [id]);
                    slots[n.Id] = selections != null && selections.TryGetValue(n.Id, out var needed)
                        ? needed.Select(offset => CopyLeaf(Leaf(n.Inputs[0], start + offset))).ToArray()
                        : slots[n.Inputs[0]].AsSpan(start, layouts[nested].Width).ToArray().Select(CopyLeaf).ToArray();
                }
                else if (n.Op == "ResultPayload")
                {
                    var result = slots[n.Inputs[0]];
                    slots[n.Id] = result.Skip(n.Literal!.Value).Select(id =>
                        Add("Require", nodes[id - 1].Kind, [result[0], id])).ToArray();
                }
                else if (n.Op == "Field" && n.Kind != TextKind.Record)
                    slots[n.Id] = [Add("Copy", n.Kind, [Leaf(n.Inputs[0], n.Literal!.Value)])];
                else if (n.Kind != TextKind.Record)
                    slots[n.Id] = [Add(n.Op, n.Kind, [.. n.Inputs.Select(Scalar)], n.Literal)];
                else if (selections != null && selections.TryGetValue(n.Id, out var offsets))
                {
                    slots[n.Id] = offsets.Select(index =>
                    {
                        int yes = Leaf(n.Inputs[1], index), no = Leaf(n.Inputs[2], index);
                        return Add("Select", nodes[yes - 1].Kind, [Scalar(n.Inputs[0]), yes, no]);
                    }).ToArray();
                }
                else if (n.Op is "Fold" or "FoldBytes")
                {
                    int[] seed = slots[n.Inputs[1]];
                    var kinds = seed.Select(id => nodes[id - 1].Kind).ToArray();
                    int pack = Add("Pack", TextKind.Record, [.. seed], layout: Layout(kinds));
                    int fold = Add(n.Op, TextKind.Record, [Scalar(n.Inputs[0]), pack]);
                    slots[n.Id] = kinds.Select((k, i) => Add("Field." + i, k, [fold])).ToArray();
                }
                else
                {
                    int[] source = n.Op switch
                    {
                        "Record" => [.. n.Inputs.SelectMany(id => slots[id])],
                        "Copy" => slots[n.Inputs[0]],
                        "Select" => slots[n.Inputs[1]],
                        _ => throw new InvalidDataException("Unsupported record producer.")
                    };
                    slots[n.Id] = source.Select((id, index) => n.Op == "Select"
                        ? Add("Select", nodes[id - 1].Kind,
                            [Scalar(n.Inputs[0]), id, slots[n.Inputs[2]][index]])
                        : Add("Copy", nodes[id - 1].Kind, [id])).ToArray();
                }
            }
            if (publish != null)
            {
                // Only status and payload cross this boundary. A successful
                // tag determines whether the payload can be observed.
                var result = slots[graph.Result];
                var payload = nodes[result[^1] - 1];
                bool option = IsOption(publish);
                if (nodes.Count == MaxSteps) throw new RecordCapacityException("Publication exceeds 256 slots.");
                bool attempted = recordResults.TryGetValue(publish, out var concrete);
                if (attempted || (!option && !IsResult(publish)))
                {
                    if (result.Length - (attempted ? 1 : 0) > MaxSteps)
                        throw new RecordCapacityException("Publication exceeds 256 operands.");
                    string name = concrete ?? publish;
                    string layout = (attempted ? "result." : "") + DescribeRecord(name);
                    nodes.Add(new(nodes.Count + 1, attempted ? "PublishRecordResult" : "PublishRecord", TextKind.Record,
                        [.. result.Skip(attempted ? 1 : 0)], graph.Nodes[graph.Result - 1].Span) { Resource = layout });
                    return new(nodes.ToImmutable(), nodes.Count);
                }
                nodes.Add(new(nodes.Count + 1, option ? "PublishOption" : "PublishResult", TextKind.Record,
                    [result[^2], result[^1]], graph.Nodes[graph.Result - 1].Span)
                    { Resource = (option ? "option." : "result.") + Name(payload.Kind) });
                return new(nodes.ToImmutable(), nodes.Count);
            }
            if (!productStep) return new(nodes.ToImmutable(), Scalar(graph.Result));
            if (nodes.Count == MaxSteps) throw new RecordCapacityException("Fold state exceeds 256 slots.");
            nodes.Add(new(nodes.Count + 1, "Pack", TextKind.Record, [.. slots[graph.Result]],
                graph.Nodes[graph.Result - 1].Span) { Resource = nodes[0].Resource });
            return new(nodes.ToImmutable(), nodes.Count);
        }
    }
}
