// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    /// <summary>Check open and closed row layouts of a standalone source
    /// without computing initializers. An array of records with collection
    /// fields needs the newer format. Separate arrays remain independent.</summary>
    public static bool UsesPrivateCollections(CompilationUnitSyntax root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.UsesArrays || root.Types.IsEmpty) return false;
        var shape = new Analysis(true, [], unified: true);
        return shape.CollectionShape(GiveTypeNames.Canonical(InferPrivateCalls(root)));
    }

    private sealed partial class Analysis
    {
        public bool CollectionShape(CompilationUnitSyntax root)
        {
            // A header needs only the containment relation. Suppress the
            // separate check for writes, which normally binds function bodies.
            collectingWrites = new(StringComparer.Ordinal);
            CloseRecords(root, null);
            return UsesPrivateCollections;
        }

        // The source-level array is one nominal, opaque value. Its private
        // representation has a homogeneous owned column for each scalar leaf
        // in declaration order. No caller can supply a raw column as an array.
        // A scalar element is a complete value. A nominal record has an
        // independently observable constructor, even with one field.
        private sealed record ArrayLayout(string Name, string Element, ImmutableArray<TextKind> Columns, int Capacity)
        {
            public bool Independent => Capacity != 0;
            public bool ContainsTemplate { get; init; }
            public int NestedGates { get; init; }
            public int CollectionDepth { get; init; }
            public int Width => Columns.Length + (Independent ? 1 + NestedGates : 0);
        }

        // A module array is identified by its public record declaration,
        // even when two owners have identical columns. The public ABI is T[],
        // never the generated product or its raw bytes.
        private readonly Dictionary<string, string> arrayOwners = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SyntaxToken> arraySites = new(StringComparer.Ordinal);
        private string? arrayNamespace;
        internal bool UsesPrivateCollections { get; private set; }

        private void BindArrayPorts(GiveUnit unit, GivePackage.Export[] imports)
        {
            arrayNamespace = unit.Name;
            // A collection must be opened by its element owner. Importing
            // just a value type for private storage is insufficient.
            var fields = (importedRecordTypes?.Values.AsEnumerable() ?? [])
                .SelectMany(t => t.ArrayElements.Select(e => (e.Element, e.Scalar, t.Owner, Site: t.Type.Name))).ToArray();
            if (fields.Length == 0 && !unit.HasArrayPorts && imports.All(i => i.ArrayElements.IsEmpty && i.ArrayRecords.IsEmpty))
                return;
            var declarations = imports.SelectMany(i => i.ArrayElements.Where(a => a.Owner == i.Owner))
                .Concat(fields.Where(f => !f.Scalar).Select(f => (f.Element, f.Owner))).ToHashSet();
            var local = unit.Root.Types.ToLookup(t => t.Name.Text, StringComparer.Ordinal);

            bool Named(string element) => local.Contains(element) || importedRecordTypes?.ContainsKey(element) == true;

            // The same non-recursive public product must be visible in every
            // participant. Flatten subsequently checks cycles and exact limits.
            bool PublicRow(string element, string owner)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Stack<string>();
                pending.Push(element);
                while (pending.TryPop(out var name))
                {
                    if (!seen.Add(name)) continue;
                    var row = owner == unit.Name && unit.Public.Contains(name) ? local[name].FirstOrDefault() :
                        importedRecordTypes?.TryGetValue(name, out var export) == true && owner == export.Owner &&
                        importedElements.Contains(name) ? export.Type : null;
                    if (row == null || row.TypeParameter != null || row.Kind != DeclarationKind.Record || row.Fields.IsEmpty)
                        return false;
                    foreach (var field in row.Fields)
                    {
                        if (field.IsPrivate && !row.IsUnion) return false;
                        string type = field.Type.Text;
                        // A nested array is checked independently at its own
                        // declaration. Imports already carry its closed name.
                        if (owner == unit.Name ? type.EndsWith("[]", StringComparison.Ordinal) :
                            importedRecordTypes![name].ArrayElements.Any(a => type == "Array_" + a.Element))
                            continue;
                        if (Named(type)) pending.Push(type);
                        else if (!GiveTypes.TryGetValue(GiveTypeNames.Spelling(type == "string" ? "text" : type), out var kind) ||
                            !OwnedScalar(kind)) return false;
                    }
                }
                return true;
            }

            // An array of primitives can be a field. Its carrier belongs
            // to the enclosing record, and cannot become a bare T[] port.
            void AddField(string element, string owner, SyntaxToken at, bool scalar)
            {
                if (!scalar)
                {
                    Add(element, owner, at);
                    return;
                }
                if (element == "string") element = "text";
                if (Named(element) || !GiveTypes.TryGetValue(element, out var kind) || !OwnedScalar(kind) ||
                    (arrayOwners.TryGetValue(element, out string? prior) && prior != owner))
                    throw unit.Error(new("GV4011", $"Expected an unambiguous owned array field for '{element}[]'.", at.Span));
                arrayOwners[element] = owner;
                arraySites.TryAdd(element, at);
            }

            void Add(string element, string? requiredOwner, SyntaxToken at)
            {
                string owner = unit.Name;
                if (!local.Contains(element) && importedRecordTypes?.TryGetValue(element, out var export) == true &&
                    declarations.Contains((element, export.Owner))) owner = export.Owner;
                if ((requiredOwner != null && requiredOwner != owner) ||
                    (!arrayOwners.ContainsKey(element) && !PublicRow(element, owner)))
                    throw unit.Error(new("GV4011", $"An owned array cannot cross this signature. " +
                        $"Declare '{element}[]' on a public function or record in the module defining the public record " +
                        $"'{element}' and import that module directly.", at.Span));
                arrayOwners[element] = owner;
                arraySites.TryAdd(element, at);
            }
            foreach (var port in GiveUnit.FunctionArrays(unit.Root, unit.Public))
                Add(port.Text[..^2], null, port);
            foreach (var port in GiveUnit.ArrayFields(unit.Root, unit.Public))
                AddField(port.Text[..^2], unit.Name, port, !Named(port.Text[..^2]));
            foreach (var (element, scalar, owner, site) in fields)
                AddField(element, owner, site with { Span = unit.FirstImportSpan }, scalar);
            foreach (var import in imports)
            {
                foreach (var (element, owner) in import.ArrayElements)
                    Add(element, owner, import.Signature.Name with { Span = unit.FirstImportSpan });
                foreach (var (name, owner) in import.ArrayRecords)
                    if (importedRecordTypes == null || !importedRecordTypes.TryGetValue(name, out var type) || type.Owner != owner || !type.ContainsArrays)
                        throw unit.Error(new("GV4011", $"Import '{owner}' directly for the collection record '{name}'.", unit.FirstImportSpan));
            }
        }

        private bool UsesIndependentLengths => lengthRows.Count != 0;
        private readonly HashSet<string> lengthRows = new(StringComparer.Ordinal);

        // A loop boundary flattens a product into lazy scalar cells. Carry
        // exactly one more cell per row that may be observed without a field.
        private int TransportWidth(string type)
        {
            int width = layouts[type].Width;
            if (!recordLayoutsVerified || !UsesIndependentLengths) return width;
            int Extra(string name) => (lengthRows.Contains(name) ? 1 : 0) +
                boundFields[name].Sum(f => f.Product is { } child ? Extra(child) : 0);
            return width + Extra(type);
        }
        private readonly Dictionary<string, ArrayLayout> arrays = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> arrayByElement = new(StringComparer.Ordinal);
        private bool arraysPrepared;
        private Func<string, bool>? exposedArrayType;

        private bool ContainsArray(string type)
        {
            if (arrays.Count == 0) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(type);
            while (pending.TryPop(out var name))
            {
                if (arrays.ContainsKey(name)) return true;
                if (!seen.Add(name) || !records.TryGetValue(name, out var record)) continue;
                foreach (var field in record.Fields) pending.Push(field.Type.Text);
            }
            return false;
        }

        // Record the exact intrinsic receiver types before adding private
        // cells. Unrelated arrays and ordinary functions named Append cannot
        // consume a loop port. Use the same binder on the original syntax,
        // stopping before evaluation, liveness and model construction.
        private HashSet<string>? collectingWrites;

        private HashSet<string>? RowWrites(CompilationUnitSyntax root, CompilationUnitSyntax closed,
            HashSet<string> nominal, Action<Analysis>? bindUnit)
        {
            if (nominal.Count == 0 || collectingWrites != null || root.LegacyColumns ||
                !closed.DescendantNodes().OfType<InvocationSyntax>().Any(c => c.Name.Text is "Append" or "ReplaceAt"))
                return null;

            Build.Cancellation.ThrowIfCancellationRequested();
            var probe = new Analysis(true, [], true, textMode, replay)
            {
                collectingWrites = new(StringComparer.Ordinal), Build = Build, ConsoleArity = ConsoleArity,
                tables = tables, collections = collections, recordFileStarts = recordFileStarts, arraySources = arraySources,
                templateScope = templateScope
            };
            if (bindUnit != null) bindUnit(probe);
            else
            {
                var syntax = probe.CloseGenerics(root);
                if (probe.errors.Count == 0) probe.CheckFunctions(syntax);
            }
            // The real pass owns diagnostics. Never infer absence of a
            // dependency from an incomplete traversal.
            return probe.errors.Count == 0 ? probe.collectingWrites : nominal;
        }

        private void DeclareArrays(Dictionary<string, (string Element, SyntaxToken Token)> pending,
            List<TypeDeclarationSyntax> products, CompilationUnitSyntax root, CompilationUnitSyntax closed,
            Action<Analysis>? bindUnit, bool scalarElementsOnly)
        {
            var rows = new Dictionary<string, TypeDeclarationSyntax>(StringComparer.Ordinal);
            foreach (var product in products) rows.TryAdd(product.Name.Text, product);
            // Only directly visible, retained record exports can supply a
            // foreign row. Their layouts are used to choose scalar columns.
            // Never redeclare them as products owned by this consumer.
            if (importedRecordTypes != null)
                foreach (var element in importedElements)
                    if (importedRecordTypes.TryGetValue(element, out var export))
                        rows.TryAdd(element, export.Type);
            var nominal = pending.Values.Select(p => p.Element).Where(rows.ContainsKey).ToHashSet(StringComparer.Ordinal);
            // Use closed nominal identity, including inferred element types.
            // Public carriers retain the exact shape chosen by their owner.
            if (scalarElementsOnly && nominal.Count != 0)
                throw new GenericError("GV2085", pending.Values.First(p => nominal.Contains(p.Element)).Token,
                    "A namespace declaring a read can store arrays of owned scalars only.");
            var writes = RowWrites(root, closed, nominal, bindUnit);
            bool Legacy(SyntaxToken at) => root.LegacyColumns ||
                arraySources?[RecordFile(at.Span)].LegacyColumns == true;

            // Widths of private child columns must be final before a parent
            // copies them. Mark the actual row types independently of array
            // declaration order. A legacy scalar column still supplies its
            // own length.
            foreach (var (name, at) in pending.Values)
                if (!Legacy(at) && rows.ContainsKey(name) &&
                    (arrayOwners.ContainsKey(name) || writes?.Contains(name) == true))
                    lengthRows.Add(name);

            bool Nested(string outer, string inner, SyntaxToken site)
            {
                if (arrayOwners.TryGetValue(outer, out var owner))
                    return arrayOwners.GetValueOrDefault(inner) == owner;
                // A private parent never introduces a collection port. Keep
                // both representations in its own namespace. The body can
                // use an imported template without importing another ABI.
                if (Legacy(site) || importedElements.Contains(outer) ||
                    arrayOwners.TryGetValue(inner, out var innerOwner) && innerOwner != arrayNamespace)
                    return false;
                UsesPrivateCollections = true;
                return true;
            }
            // A closed application is local to its consumer. Its open declaration
            // can come from another module. Only an ordinary record can use
            // its declaration span to establish ownership here.
            var applications = recordFileStarts == null || generatedRecords.Count == 0 ? null :
                generatedRecords.Values.ToHashSet(StringComparer.Ordinal);
            // Layout precedes ordinary record binding. Expand only this local
            // view so width, column order and nested gates agree with boundFields.
            // Keep the original products for the declaring validators.
            var inherited = new HashSet<string>(StringComparer.Ordinal);
            var resolving = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in pending.Keys) ResolveLayout(name);

            ArrayLayout ResolveLayout(string name)
            {
                if (arrays.TryGetValue(name, out var known)) return known;
                var (element, token) = pending[name];
                if (resolving.Contains(name))
                    throw new GenericError("GV2087", token, "An array element cannot contain itself through its fields.");
                if (resolving.Count >= RecordDepth)
                    throw new GenericError("GV2087", token, $"A collection layout can contain at most {RecordDepth} nested arrays.");
                resolving.Add(name);
                var path = new HashSet<string>(StringComparer.Ordinal);
                // Measure shared subtrees once before expanding their columns.
                var measured = new Dictionary<string, int>(StringComparer.Ordinal);
                int columns = Measure(element);
                // Each column adds ".cN.bytes". Count the extra digits for
                // indices 10 onwards, 100 onwards and so on, without expanding.
                long chars = "record.".Length + name.Length + (long)columns * ".c0.bytes".Length;
                for (long first = 10; first < columns; first *= 10) chars += columns - first;
                if (chars > MaxDescriptorChars)
                    throw new GenericError("GV2087", token, "The array columns cannot fit in a host string.");
                // Each field retains two tokens and a leaf reference.
                long storage = columns * (3L * IntPtr.Size + sizeof(int)) + chars * sizeof(char);
                if (storage >= GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)
                    throw new GenericError("GV2087", token, "The expanded array columns exceed the host memory budget.");
                var leaves = ImmutableArray.CreateBuilder<TextKind>(columns);
                bool containsTemplate = false;
                int depth = 1;
                Flatten(element);
                bool legacy = Legacy(token);
                int capacity = !legacy && (arrayOwners.ContainsKey(element) || writes?.Contains(element) == true) && rows.ContainsKey(element)
                    ? leaves.Min(k => ColumnOperation.Capacity(Name(k))) : 0;
                var layout = new ArrayLayout(name, element, leaves.MoveToImmutable(), capacity)
                    { ContainsTemplate = containsTemplate, CollectionDepth = depth };
                // Children have been visited, including any public row
                // gates, before a parent asks for this width.
                if (layout.Independent)
                    layout = layout with { NestedGates = CountGates(element) - 1 };
                arrays.Add(name, layout);
                if (layout.Independent) lengthRows.Add(element);
                resolving.Remove(name);
                return layout;

                int Measure(string type)
                {
                    if (measured.TryGetValue(type, out int knownWidth)) return knownWidth;
                    if (path.Count > RecordDepth || !path.Add(type))
                        throw new GenericError("GV2087", token, $"An array needs an acyclic layout of at most {RecordDepth} nested records.");
                    long width = 0;
                    if (rows.TryGetValue(type, out var row))
                    {
                        if (row.Kind == DeclarationKind.Record && row.BaseType != null)
                        {
                            if (Legacy(token) || arrayOwners.ContainsKey(element) || importedElements.Contains(type) ||
                                ForeignRecord(token.Span, row.Name.Span))
                                throw new GenericError("GV2087", token, "Inherited array rows require private local storage.");
                            if (inherited.Add(type))
                            {
                                row = ResolveContract(row, rows, out var chain,
                                    (at, message) => throw new GenericError("GV2006", at, message));
                                if (chain.Any(t => exposedArrayType?.Invoke(t.Name.Text) == true ||
                                    ForeignRecord(row.Name.Span, t.Name.Span)))
                                    throw new GenericError("GV2087", token, "Inherited array rows require private local storage.");
                                rows[type] = row;
                            }
                        }
                        foreach (var field in row.Fields) width += Measure(field.Type.Text);
                    }
                    else if (pending.TryGetValue(type, out var child) && Nested(element, child.Element, token))
                        width = ResolveLayout(type).Width;
                    else
                        width = 1;
                    path.Remove(type);
                    if (width > RecordLeaves)
                        throw new GenericError("GV2087", token, $"An array element can use at most {RecordLeaves} storage columns.");
                    return measured[type] = (int)width;
                }

                void Flatten(string type)
                {
                    if (path.Count > RecordDepth)
                        throw new GenericError("GV2087", token, $"An array element can contain at most {RecordDepth} nested records.");
                    if (rows.TryGetValue(type, out var row))
                    {
                        if (arrayOwners.ContainsKey(element)) lengthRows.Add(type);
                        if (importedElements.Contains(type)) UsesImportedElements = true;
                        if (applications?.Contains(type) == true)
                            containsTemplate |= privateApplications?.Contains(type) == true;
                        else if (ForeignRecord(token.Span, row.Name.Span))
                            throw new GenericError("GV2087", token, "An array needs locally owned record fields.");
                        if (row.Kind != DeclarationKind.Record || row.Fields.IsEmpty || !path.Add(type))
                            throw new GenericError("GV2087", token, "An array needs a finite, concrete element layout.");
                        foreach (var field in row.Fields) Flatten(field.Type.Text);
                        path.Remove(type);
                        return;
                    }
                    // A variable-length field has a fixed number of typed
                    // column handles and size/gate cells. Use the same order
                    // as the generated record regardless of declaration order.
                    if (pending.TryGetValue(type, out var child) && Nested(element, child.Element, token))
                    {
                        var inner = ResolveLayout(type);
                        depth = Math.Max(depth, inner.CollectionDepth + 1);
                        if (depth > RecordDepth)
                            throw new GenericError("GV2087", token, $"A collection layout can contain at most {RecordDepth} nested arrays.");
                        for (int i = 0; i < inner.Width; i++)
                            leaves.Add(i < inner.Columns.Length ? TextKind.Bytes : TextKind.Int);
                        return;
                    }
                    if (type == "string" && !importedRecords.Contains(type)) type = "text";
                    if (pending.ContainsKey(type) || importedRecords.Contains(type) ||
                        !GiveTypes.TryGetValue(GiveTypeNames.Spelling(type), out var kind) || !OwnedScalar(kind))
                        throw new GenericError("GV2087", token, "Expected owned scalar leaves or a collection within the same owner.");
                    leaves.Add(kind);
                }
            }

            // A nested row can later become an array element in its own
            // right. Keep that path's prerequisite separate from both its
            // payload and its siblings. Determine the set of row types first
            // so the order of the declarations cannot affect their layout.
            foreach (var (name, (element, token)) in pending)
            {
                var layout = arrays[name];
                if (UsesIndependentLengths && rows.ContainsKey(element) && !arrayOwners.ContainsKey(element))
                {
                    int children = CountGates(element) - (layout.Independent ? 1 : 0);
                    arrays[name] = layout = layout with { NestedGates = children };
                }
                SyntaxToken Label(string text) => new(TokenKind.Identifier, text, token.Span, []);
                products.Add(new(Label(name), null, token.Span)
                {
                    Kind = DeclarationKind.Record,
                    Fields = [.. Enumerable.Range(0, layout.Width).Select(i =>
                        new FieldSyntax(Label(i < layout.Columns.Length ? "bytes" : "int"),
                            Label(i == layout.Columns.Length ? "length" :
                                "c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), token.Span))]
                });
            }

            int CountGates(string name)
            {
                if (!rows.TryGetValue(name, out var type)) return 0;
                long count = lengthRows.Contains(name) ? 1 : 0;
                foreach (var field in type.Fields) count += CountGates(field.Type.Text);
                if (count > MaxDescriptorChars / ".c0.int".Length)
                    throw new GenericError("GV2087", type.Name, "Array validation columns cannot fit in a host string.");
                return (int)count;
            }
        }

        private Value EmptyArray(InvocationSyntax call, Definition function, Context scope, EmitValue emit)
        {
            var owner = function.LexicalSyntax;
            string? id = owner.ClosedType != null
                ? owner.LocalPorts?.GetValueOrDefault(call.Name.Span.Start)?.Text
                : closedRecords.GetValueOrDefault(call.Name.Text);
            if (!call.Arguments.IsEmpty || id == null || !arrays.TryGetValue(id, out var layout))
            {
                Error("GV2087", call.Span, "Use an owned element type and empty parentheses to start an array.");
                return default;
            }
            NoteLocal(call.Name, TextKind.Record, id);
            return EmptyArray(layout, call.Span, function, scope, emit);
        }

        private Value EmptyArray(ArrayLayout layout, TextSpan span, Definition function, Context scope, EmitValue emit)
        {
            int[] slots = new int[layout.Width];
            // Preserve existing plans when the empty columns and their record
            // fit together. Otherwise reuse immutable empty storage by port.
            int producers = layout.Columns.Length + (layout.Independent ? 1 : 0);
            Dictionary<TextKind, int>? shared = !OriginalLayout && producers + 1 > MaxSteps ? new() : null;
            foreach (var (i, kind) in layout.Columns.Index())
            {
                if (shared != null && shared.TryGetValue(kind, out int existing))
                {
                    slots[i] = existing;
                    continue;
                }
                slots[i] = emit("Bytes", TextKind.Bytes, [], span, scope).Slot;
                shared?.Add(kind, slots[i]);
                function.Steps[^1] = function.Steps[^1] with { Bytes = new ByteConstant(OwnedColumn.Empty(Name(kind))) };
            }
            if (layout.Independent)
            {
                int zero = emit("Const", TextKind.Int, [], span, scope, literal: 0).Slot;
                Array.Fill(slots, zero, layout.Columns.Length, slots.Length - layout.Columns.Length);
            }
            return emit("Record", TextKind.Record, slots, span, scope, resource: layout.Name) with { Product = layout.Name };
        }

        private static int ArrayCount(Value receiver, ArrayLayout layout, TextSpan span, Context scope, EmitValue emit)
        {
            if (layout.Independent)
                return emit("Field", TextKind.Int, [receiver.Slot], span, scope, literal: layout.Columns.Length).Slot;
            var first = emit("Field", TextKind.Bytes, [receiver.Slot], span, scope, literal: 0);
            return emit("ColumnCount." + Name(layout.Columns[0]), TextKind.Int, [first.Slot], span, scope).Slot;
        }

        private Value ArrayUpdate(InvocationSyntax call, Value receiver, Value index, Value item,
            Definition function, Context scope, EmitValue emit)
        {
            if (receiver.Product == null || !arrays.TryGetValue(receiver.Product, out var layout))
            {
                Error("MS5108", call.Arguments[0].Span, "Expected an owned array.");
                return default;
            }
            bool set = call.Name.Text == "ReplaceAt";
            if (set && index.Kind != TextKind.Int)
            {
                Error("GV2032", call.Arguments[1].Span, "Expected an int array index.");
                return default;
            }
            string element = layout.Element;
            collectingWrites?.Add(element);
            var kind = records.ContainsKey(element) ? TextKind.Record : layout.Columns[0];
            item = ConvertPrimitive(item, kind, call.Arguments[^1].Span, scope, emit);
            if (item.Kind != kind || kind == TextKind.Record && item.Product != element)
            {
                Error("MS5108", call.Arguments[^1].Span, $"Expected an element of type {DisplayRecord(element)}.");
                return default;
            }

            int[] slots = new int[layout.Width];
            int at = 0;
            int gate = layout.Columns.Length + 1;
            Write(item);
            if (layout.Independent)
            {
                // Keep the old shape, index and new constructor in source order.
                // Serial edges still demand the original fields. Projection of
                // one column below never needs an unrelated column's cells.
                int start = function.Steps.Count;
                int size = ArrayCount(receiver, layout, call.Arguments[0].Span, scope, emit);
                int arg = set ? emit("Copy", TextKind.Int, [index.Slot], call.Arguments[1].Span, scope).Slot
                    : emit("Const", TextKind.Int, [], call.Span, scope, literal: layout.Capacity).Slot;
                emit("RecordReady", TextKind.Int, [item.Slot], call.Arguments[^1].Span, scope);
                slots[layout.Columns.Length] = emit(set ? "CountReplace" : "CountAppend", TextKind.Int, [size, arg], call.Span,
                    scope with { Start = start, End = function.Steps.Count }).Slot;
            }
            NoteLocal(call.Name, TextKind.Record, layout.Name);
            return emit("Record", TextKind.Record, slots, call.Span, scope, resource: layout.Name) with { Product = layout.Name };

            void Write(Value value)
            {
                if (value.Product is { } row)
                {
                    foreach (var field in boundFields[row])
                        Write(field.Project(value, call.Arguments[^1].Span, scope, emit));
                    if (layout.Independent && row != element && lengthRows.Contains(row))
                    {
                        // Mirror the previous-value dependency of a column
                        // edit without asking for any of that column's bytes.
                        int first = function.Steps.Count;
                        emit("Field", TextKind.Int, [receiver.Slot], call.Arguments[0].Span, scope, literal: gate);
                        slots[gate++] = emit("RecordReady", TextKind.Int, [value.Slot], call.Arguments[^1].Span,
                            scope with { Start = first, End = first + 1 }).Slot;
                    }
                    return;
                }
                int column = at++;
                int bytes = emit("Field", TextKind.Bytes, [receiver.Slot], call.Arguments[0].Span, scope, literal: column).Slot;
                string operation = (set ? "ColumnSet." : "ColumnAppend.") + Name(layout.Columns[column]);
                slots[column] = emit(operation, TextKind.Bytes,
                    set ? [bytes, index.Slot, value.Slot] : [bytes, value.Slot], call.Span, scope).Slot;
            }
        }

        private Value ArrayRead(Value receiver, ArrayLayout layout, int index, TextSpan span, Context scope,
            EmitValue emit, Definition function, bool indexed = true)
        {
            // An explicit indexed expression owes the index and its bounds
            // even when a subsequent append needs just the constructor.
            // A foreach cursor already checked the same receiver's length.
            int start = function.Parameters.Length + function.Steps.Count;
            var construction = scope;
            if (indexed && (layout.Independent || layout.NestedGates > 0))
            {
                int length = ArrayCount(receiver, layout, span, scope, emit);
                int first = function.Steps.Count;
                emit("CountReplace", TextKind.Int, [length, index], span, scope);
                construction = scope with { Start = first, End = first + 1 };
            }
            int at = 0;
            int gate = layout.Columns.Length + 1;
            var item = Read(boundFields.ContainsKey(layout.Element) ? layout.Element : null);
            // Remember the generated range separately from the receiver and
            // index expressions, which are already bound when the read starts.
            if (!OriginalLayout && item.Kind == TextKind.Record && function.IsStep &&
                !scope.Required && scope.Start == scope.End)
            {
                if (!indexedRows.TryGetValue(function, out var rows)) indexedRows.Add(function, rows = []);
                rows.Add(item.Slot, new(receiver.Slot, layout.Name, index, span, start, indexed));
            }
            return item;

            Value Read(string? type)
            {
                if (type != null)
                {
                    // The source constructor gated these fields on the way
                    // into storage. Reusing them must not repeat a predicate.
                    int[] fields = [.. boundFields[type].Select(f => Read(f.Product).Slot)];
                    var prerequisite = construction;
                    if (layout.Independent && type != layout.Element && lengthRows.Contains(type))
                    {
                        int first = function.Steps.Count;
                        emit("Field", TextKind.Int, [receiver.Slot], span, construction, literal: gate++);
                        prerequisite = scope with { Start = first, End = first + 1 };
                    }
                    return emit("Record", TextKind.Record, fields, span, prerequisite, resource: type) with { Product = type };
                }
                var kind = layout.Columns[at];
                var data = emit("Field", TextKind.Bytes, [receiver.Slot], span, scope, literal: at++);
                return emit("ColumnGet." + Name(kind), kind, [data.Slot, index], span, scope);
            }
        }
    }
}
