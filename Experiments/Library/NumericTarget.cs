// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using Monad.Computation;

namespace Monad.Library;

/// <summary>Lower the same checked, demand-driven scalar program to structured
/// integer instructions. Both backends use i64 cells. Narrow signed values
/// are sign-extended, other narrow values zero-extended. A 64-bit word keeps
/// its entire bit pattern. No plan reader is deployed.</summary>
internal abstract partial class NumericTarget
{
    internal static string RecordVersion(ScalarPlan plan) =>
        plan.Input == "bytes" ? "give.record-cil.v2" : "give.record-cil.v1";
    internal static string Version(ScalarPlan plan) => plan.UsesPrimitives ? "give.numeric.v2" : "give.numeric.v1";
    protected enum Op
    {
        Add, Sub, Mul, Div, Rem, And, Or, Xor, Shl, Shr, Ushr, Eq, Ne, Lt, Gt, Lte, Gte,
        UnsignedLte, UnsignedGt, Truth, Eqz, Signed32, UnsignedDiv, UnsignedRem,
        Load, Store, Constant, Remember, Clear, If, Else, End, Loop, Repeat, Return, ReadTable, SmallQuotient, ReadSpanByte,
        DestinationLength, WriteByte, PayloadOverlap, CopyPayload, PopCount64,
        BeginField, AbortField, EndField
    }
    protected abstract void Start(int inputs, int locals);
    protected abstract void Get(int local);
    protected abstract void Set(int local);
    protected abstract void Literal(long value);
    protected virtual void SmallQuotient(int divisor) { Literal(divisor); Emit(Op.Div); }
    // The index is already checked against the selected view. Replace its
    // i64 cell on the evaluation stack with a zero-extended byte.
    protected abstract void ReadTable(NumericTable table);
    protected abstract void Emit(Op operation);
    protected abstract void If(Op condition);
    protected abstract void Else();
    protected abstract void End();
    protected abstract void Exit(int error, int result = -1);

    protected virtual void PublishRecord(int[] fields) =>
        throw new InvalidDataException("GV3010: This target cannot publish a record.");

    internal static ImmutableArray<string> Inputs(ScalarPlan plan) =>
        plan.InputLayout?.Leaves ?? (plan.Input == null ? [] : [plan.Input]);

    internal static void Validate(ScalarPlan plan, FrozenProgram? program = null, bool record = false, bool writer = false,
        bool cil = false)
    {
        static bool Numeric(string type) => type is "int" or "long" or "bool" || Integral.Extended(type);
        bool span = record && plan.Input == "bytes";
        string version = writer ? (Payload(plan) == null ? WriterVersion : PayloadWriterVersion) :
            record ? RecordVersion(plan) : Version(plan);
        if (writer) ValidateWriter(plan);
        if (record && (plan.OutputLayout == null || plan.Body.Roots.Length != 1 ||
            plan.Body.Steps[plan.Body.Result - 1].Activity is not { Name: "PublishRecord", Guards.IsEmpty: true } ||
            plan.HasFoldSteps))
            throw new InvalidDataException($"GV3010: {version} needs one numeric record result without legacy folds.");
        if (program != null && !ReferenceEquals(program.Plan, plan))
            throw new InvalidDataException("Expected the verified frozen reader plan.");
        var inputs = program?.Arguments ?? Inputs(plan);
        // A typed record is one argument. Its layout is already verified
        // by RecordLayout. The flat numeric and writer ABIs keep their cap.
        if (!record && inputs.Length > 64)
            throw new InvalidDataException($"GV3010: {version} accepts 64 input leaves, received {inputs.Length}.");
        if (!span && !writer && !inputs.All(Numeric))
            throw new InvalidDataException($"GV3010: {version} needs integer, bit, char or bool input leaves. Received {plan.Input}.");
        var nested = (record || cil) && program == null && NestedColumns(plan) ? new NestedSources(plan) : null;
        var origins = plan.UsesColumns && nested == null ? new ColumnOrigins(plan) : null;
        ValidateBody("main", plan.Body);
        foreach (var (name, body) in plan.Functions.OrderBy(p => p.Key, StringComparer.Ordinal))
            ValidateBody(name, body);
        if (!record && !writer && !Numeric(plan.Output)) throw new InvalidDataException($"GV3010: {version} needs one numeric or Boolean result.");

        void ValidateBody(string name, Plan body)
        {
            foreach (var step in body.Steps)
            {
                var a = step.Activity;
                if (record && a.Name == "PublishRecord") continue;
                if (nested != null)
                {
                    if (ColumnOperation.TryParse(a.Name, out _, out string column) &&
                        (column == "bytes" || Numeric(column)))
                    {
                        if (span && !nested.CanRead(name, a.Inputs[0], column: true))
                            throw new InvalidDataException($"GV3010: {version} cannot use a borrowed column at {name} slot {a.Id}.");
                        continue;
                    }
                    if (a.Name == "Retain" || (a.Name is "ByteAt" or "Slice" ||
                        a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal)) &&
                        body.Steps[a.Inputs[0] - 1].Activity.Type == "bytes" &&
                        !nested.CanRead(name, a.Inputs[0], column: false))
                        throw new InvalidDataException($"GV3010: {version} cannot lower {a.Name} on nested columns at {name} slot {a.Id}.");
                }
                if (!writer && program == null && plan.UsesIteration &&
                    NumericStateOperation(a, body, record && (span || plan.HasByteConstants))) continue;
                if (writer && WriterOperation(body, a)) continue;
                if (origins?.AdmitEdit(name, a) == true) continue;
                if (a.Form == Form.Argument && (name == "main" || Numeric(a.Type))) continue;
                if (a.Name is "IterationResult" or "BlockResult" && Numeric(body.Steps[a.Inputs[1] - 1].Activity.Type))
                    continue;
                if (program != null && name == "main" && a.Type == "bytes" &&
                    a.Name.StartsWith("Field.", StringComparison.Ordinal)) continue;
                if (ColumnOperation.TryParse(a.Name, out var operation, out var port) &&
                    operation is "ColumnCount" or "ColumnGet" && Numeric(port) &&
                    origins?.CanRead(name, a.Inputs[0], port) == true) continue;
                if (a is { Form: Form.Apply, Effect: Effect.Pure, Type: "int", Inputs: [var size, var argument] } &&
                    a.Name is "CountAppend" or "CountReplace" &&
                    body.Steps[size - 1].Activity.Type == "int" &&
                    body.Steps[argument - 1].Activity.Type == "int") continue;
                if ((span || program != null || plan.HasByteConstants) && Numeric(a.Type) &&
                    a.Name.StartsWith("IterateBytes.", StringComparison.Ordinal)) continue;
                // Captures alias the caller's stable byte source. A borrowed
                // span can be sliced or read, but cannot transfer ownership.
                if ((span || plan.HasByteConstants || program != null) &&
                    (a.Name is "Bytes" or "ByteAt" or "ByteCount" or "Slice" || !span && a.Name == "Retain" ||
                    a.Type is "bytes" or "view" && (a.Name is "Copy" or "Require" or "Select" ||
                        name != "main" && a.Form == Form.Argument && a.Id > 2))) continue;
                if (Numeric(a.Type) && (a.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                    a.Name.StartsWith("Iterate.", StringComparison.Ordinal) || Iteration.IsRange(a.Name) ||
                    a.Name is "BitAt" or "BitAtEnd" or "WithBit" or "WithBitEnd" or "BitNot" or "CastChecked" or "ConstU64" or
                    "Const" or "Const64" or "Select" or "Copy" or "Require" or "Widen" or "Narrow" or
                    "Truth" or "Nonzero" or "Not" or "Flag" or "Same" or "Different" or "Less" or "Greater" or
                    "AtLeast" or "AtMost" or "Add" or "Sub" or "Mul" or "Div" or "Mod" or "BitAnd" or "BitOr" or
                    "BitXor" or "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")) continue;
                throw new InvalidDataException($"GV3010: {version} cannot lower {a.Name} ({a.Type}) at {name} slot {a.Id}.");
            }
        }
    }

    // Use the emission schedule itself for inspection. The public plan
    // and deployment manifest carry no target decisions or trusted proofs.
    internal static object Describe(ScalarPlan plan, FrozenProgram? program = null)
    {
        Validate(plan, program);
        var schedule = new Schedule(plan, program);
        schedule.Build();
        return schedule.Write(null)!;
    }

    protected void Lower(ScalarPlan plan, FrozenProgram? program = null)
    {
        var schedule = new Schedule(plan, program);
        schedule.Build();
        schedule.Write(this);
    }

    // A completed cell is available throughout the remainder of its block.
    // A possible cell needs a flag only if it is actually requested again.
    // Signed conditions let a selected arm consume its own guard directly.
    private sealed class Path
    {
        internal HashSet<int> Ready { get; } = [];
        internal HashSet<int> Possible { get; } = [];
        internal HashSet<int> Conditions { get; } = [];

        // Older cells belong to an enclosing invocation. They may already
        // have completed on an earlier visit to the current loop.
        internal int RepeatedThrough { get; set; }
        internal int InputGuard { get; set; }

        internal Path Fork(int guard = 0)
        {
            var branch = new Path { RepeatedThrough = RepeatedThrough, InputGuard = InputGuard };
            branch.Ready.UnionWith(Ready);
            branch.Possible.UnionWith(Possible);
            branch.Conditions.UnionWith(Conditions);
            if (guard != 0) branch.Conditions.Add(guard);
            return branch;
        }

        internal void Join(Path yes, Path no)
        {
            yes.Ready.IntersectWith(no.Ready);
            Ready.UnionWith(yes.Ready);
            Possible.UnionWith(yes.Possible);
            Possible.UnionWith(no.Possible);
        }
    }

    private sealed partial class Schedule(ScalarPlan plan, FrozenProgram? program)
    {
        private readonly ImmutableArray<string> inputs = program?.Arguments ?? Inputs(plan);
        private bool SpanInput => program == null && plan.Input == "bytes" && plan.OutputLayout != null;
        private readonly List<Activity> activities = [.. plan.Body.Steps.Select(s => s.Activity)];
        private readonly List<int> slots = [.. new int[plan.Body.Steps.Length + 1]];
        private readonly List<bool> direct = [.. new bool[plan.Body.Steps.Length + 1]];
        private readonly Dictionary<int, long> constants = [];
        private const int ExpansionLimit = 4096;
        private int expansions;

        private Activity At(int id) => activities[id - 1];
        // Root-only signed facts cannot justify removing checks inside a
        // visit, across a changing accumulator or for an unsigned word.
        private static readonly ScalarProof.Interval Unknown = new(long.MinValue, long.MaxValue);
        private bool DynamicChecks => Writer || plan.OutputLayout != null || program != null || plan.UsesIteration || plan.UsesPrimitives ||
            plan.HasByteConstants || plan.UsesArrayLengths;
        private ScalarProof.NumericFact Fact(int id)
        {
            if (DynamicChecks) return new(Unknown, Unknown, Unknown, false, null);
            var fact = plan.Proof.NumericAt(id)!.Value;
            // The literal itself is total once the entry gate has succeeded.
            return entryGate != 0 && plan.Body.Steps[id - 1].Activity is
                { Form: Form.Constant, Literal: int n, After: [var dependency] } && dependency == entryGate
                ? fact with { Closed = n } : fact;
        }
        private bool Proven(int id) => !DynamicChecks && plan.Proof.Proven(plan.Body, id);
        private int Value(int id) => inputs.Length + 2 * (id - 1);
        private int Flag(int id) => Value(id) + 1;

        internal void Build()
        {
            int result = Writer ? PrepareWriter() : plan.Body.Result;
            // The bytes input cell holds the actual span length. Check
            // the Give bytes limit even when no read will be demanded.
            if (SpanInput || payload != null)
            {
                Get(payload?.Offset ?? 0); Literal(Monad.Runtime.Library.MaxUnits); Emit(Op.Gt); FailIf(5);
            }
            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] == "int") FitsInt(i, 5);
                if (Integral.Extended(inputs[i])) ValidateCell(i, inputs[i], inputs[i] == "ulong", 5);
                if (inputs[i] == "bool")
                {
                    Get(i); Literal(-2); Emit(Op.And); FailIf(5);
                }
            }
            FindEntryGate();
            FindWords(plan.Body);
            foreach (var a in activities)
            {
                int id = a.Id;
                slots[id] = Value(id);
                if (Fact(id).Closed is long closed)
                {
                    constants.Add(slots[id], closed);
                    direct[id] = true;
                }
                else if (program != null && a.Type == "bytes" && (a.Form == Form.Argument ||
                    a.Name.StartsWith("Field.", StringComparison.Ordinal)))
                {
                    int leaf = a.Form == Form.Argument ? 0 : int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                    external.Add(id, program.Table(leaf));
                    // Byte cells carry an offset into a statically selected
                    // window. Completion predecessors remain demand edges.
                    constants.Add(slots[id], 0);
                    direct[id] = a.After.IsEmpty;
                }
                else if (a.Form == Form.Argument)
                {
                    // A borrowed parameter starts at offset zero within
                    // the caller's span, regardless of its backing storage.
                    if (SpanInput) constants.Add(slots[id], 0);
                    else slots[id] = 0;
                    direct[id] = true;
                }
                else if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
                {
                    int leaf = int.Parse(a.Name.AsSpan(6), CultureInfo.InvariantCulture);
                    slots[id] = program?.Position(leaf) ?? leaf;
                    direct[id] = a.After.IsEmpty;
                }
                else if (a.Name is "Copy" or "Widen" or "Flag" ||
                    (a.Name == "Narrow" && Proven(id)) ||
                    (a.Name is "Truth" or "Nonzero" && Fact(id).Left is { Min: >= 0, Max: <= 1 }))
                {
                    slots[id] = slots[a.Inputs[0]];
                    direct[id] = direct[a.Inputs[0]] && a.After.IsEmpty;
                }
            }
            var path = new Path();
            if (entryGate != 0) Demand(entryGate, path);
            if (At(result) is { Name: "PublishRecord" } publish)
            {
                // Match ScalarRunner's publication order. A single Path shares
                // completed cells and readiness flags across all result fields.
                foreach (int dependency in publish.After) Demand(dependency, path);
                foreach (int field in publish.Inputs) Demand(field, path);
                recordSlots = [.. publish.Inputs.Select(id => slots[id])];
                return;
            }
            Demand(result, path);
            if (Writer)
            {
                // Give faults win even if the destination is empty. After this
                // gate only cached values and established choices are needed.
                Get(slots[result]); Emit(Op.DestinationLength); Emit(Op.Gt); FailIf(ShortDestination);
                if (payload != null)
                {
                    Get(slots[result]); Emit(Op.PayloadOverlap); FailIf(Overlap);
                }
                PublishBytes(result);
            }
            if (constants.TryGetValue(slots[result], out long value))
            {
                Literal(value); Set(slots[result]);
            }
            Exit(0, slots[result]);
        }

        private void Count()
        {
            if (++expansions > ExpansionLimit)
                throw new InvalidDataException($"GV3011: numeric control flow exceeds {ExpansionLimit} expanded activities. Split the body.");
        }

        private void Demand(int id, Path outer, Projection? projection = null)
        {
            if (outer.Ready.Contains(id)) return;
            if (plan.UsesIteration && !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new InvalidDataException("GV3011: nested numeric demand exceeds the available compiler stack.");
            var a = At(id);
            bool guarded = !a.Guards.IsEmpty && !a.Guards.All(outer.Conditions.Contains);
            if (!guarded && direct[id]) return;
            Count();
            int target = slots[id];
            bool cached = NeedsReadyTest(id, outer);
            var path = cached || guarded ? outer.Fork() : outer;
            if (cached) { Get(Flag(id)); Emit(Op.Eqz); If(); }
            int blocks = 0;
            foreach (int guard in a.Guards)
            {
                if (path.Conditions.Contains(guard)) continue;
                Demand(Math.Abs(guard), path);
                Get(slots[Math.Abs(guard)]);
                if (guard < 0) Emit(Op.Eqz);
                If();
                blocks++;
                path.Conditions.Add(guard);
            }
            foreach (int dependency in a.After) Demand(dependency, path);
            bool proven = Proven(id);
            if (Iteration.StepName(a.Name) is { } step)
                Iterate(a, step, path, projection);
            else if (a.Name == "BlockState")
            {
                // A state is ready once its predecessors are satisfied.
                // Its fields are demanded independently.
            }
            else if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
                ReadState(a, path, target);
            else if (a.Form == Form.Select && Range(a) is { } bounds)
            {
                Demand(bounds.Subject, path);
                Interval(slots[bounds.Subject], bounds.Min, bounds.Max);
                Set(target);
            }
            else if (a.Form == Form.Select)
            {
                int flag = a.Inputs[0];
                Demand(flag, path);
                ShareProducer(a, path);
                var yes = path.Fork(flag);
                var no = path.Fork(-flag);
                if (!DynamicChecks && InputTest(flag) != null)
                {
                    yes.InputGuard = flag;
                    no.InputGuard = -flag;
                }
                Get(slots[flag]); If();
                Demand(a.Inputs[1], yes);
                Get(slots[a.Inputs[1]]); Set(target);
                Else();
                Demand(a.Inputs[2], no);
                Get(slots[a.Inputs[2]]); Set(target);
                End();
                path.Join(yes, no);
                if (a.Type == "bytes" && editedLengths.Count != 0) JoinColumn(a);
            }
            else if (a.Name == "Require")
            {
                int predicate = a.Inputs[0];
                if (proven) Demand(predicate, path);
                else if (DynamicChecks)
                {
                    visitChecks.Add(id);
                    Demand(predicate, path);
                    Get(slots[predicate]); Emit(Op.Eqz); FailIf(4);
                }
                else Require(predicate, path);
                path.Conditions.Add(predicate);
                // Require(p,p) used solely for entry success has no payload consumer.
                if (id != entryGate)
                {
                    Demand(a.Inputs[1], path);
                    Get(slots[a.Inputs[1]]); Set(target);
                }
            }
            else if (a.Form == Form.Constant && !direct[id])
            {
                // A serial literal still has completion obligations.
                // Keep private column handles distinct from table offsets.
                if (Writer && a.Text != null) Literal(System.Text.Encoding.UTF8.GetByteCount(a.Text));
                else if (graph != null && a.Bytes != null) Literal(a.Id);
                else Literal(a.Bytes != null ? 0 : a.Literal!.Value);
                Set(target);
            }
            else if (!direct[id] && target == Value(id) && words.TryGetValue(id, out var word))
                EmitWord(a, path, word, target);
            else if (!direct[id] && a.Form != Form.Argument)
            {
                foreach (int operand in a.Inputs) Demand(operand, path);
                if (target == Value(id) && !external.ContainsKey(id))
                    Operation(a, proven, target, slots[a.Inputs[0]], a.Inputs.Length > 1 ? slots[a.Inputs[1]] : -1);
            }
            for (int i = 0; i < blocks; i++) End();
            Remember(Flag(id));
            if (cached) End();
            if (path != outer) outer.Possible.UnionWith(path.Possible);
            outer.Ready.Add(id);
            outer.Possible.Add(id);
            // Even a cache hit on an unguarded read means its producer
            // executed. Preserve this fact across the arms of a selection.
            if (Plain(a) && a.Name.StartsWith("BlockField.", StringComparison.Ordinal) &&
                seedProducer.TryGetValue(a.Inputs[0], out int prior)) outer.Ready.Add(prior);
        }

        private void FailIf(int error) { If(); Exit(error); End(); }
        private void FitsInt(int slot, int error)
        {
            Get(slot); Get(slot); Emit(Op.Signed32); Emit(Op.Eq); Emit(Op.Eqz); FailIf(error);
        }

        // Only verified immutable views can reach this lowering. Each
        // slice checks its own parent before adding its absolute offset.
        private void TableOperation(Activity a, int dst, int origin, int index, Activity source, string action, int length = -1)
        {
            while (source.Name is "Slice" or "Copy" or "Retain" or "Require")
            {
                if (source.Name == "Slice" && length < 0) length = slots[source.Inputs[2]];
                source = At(source.Inputs[source.Name == "Require" ? 1 : 0]);
            }
            if (source.Form == Form.Select)
            {
                // Demand already evaluated the predicate and only the selected
                // arm. Reuse that choice to resolve the literal and its length.
                // Charge each split so a shared DAG cannot expand unboundedly.
                Count();
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    throw new InvalidDataException("GV3011: nested table selection exceeds the available compiler stack.");
                Get(slots[source.Inputs[0]]); If();
                TableOperation(a, dst, origin, index, At(source.Inputs[1]), action, length);
                Else();
                TableOperation(a, dst, origin, index, At(source.Inputs[2]), action, length);
                End();
                return;
            }
            if (graph != null)
            {
                // A private bytes slot selects storage. Only a view carries
                // an offset into that storage. Never use a handle as an index.
                int offset = At(a.Inputs[0]).Type == "bytes" ? -1 : origin;
                WithColumn(source.Id, handle => TableWindow(a, dst, offset, index, action, length,
                    handle, handle == 0 ? null : Table(handle)));
                return;
            }
            TableWindow(a, dst, origin, index, action, length, source.Id,
                SpanInput && source.Form == Form.Argument ? null : Table(source.Id));
        }

        private void TableWindow(Activity a, int dst, int origin, int index, string action, int length,
            int tableId, NumericTable? table)
        {
            void Offset() { if (origin < 0) Literal(0); else Get(origin); }
            void Length()
            {
                if (length >= 0) Get(length);
                else if (table is { } data) Literal(data.Length);
                else Get(0);
            }

            if (action == "ByteCount") Length();
            else if (action == "Retain")
            {
                // Retain is observable even when its only consumer reads a
                // single byte. Check the owned value limit at its demand.
                visitChecks.Add(a.Id);
                Length(); Literal(Monad.Runtime.Library.MaxUnits); Emit(Op.Gt); FailIf(5);
                Get(origin);
            }
            else if (action == "Slice")
            {
                visitChecks.Add(a.Id);
                int count = slots[a.Inputs[2]];
                // Both operands are sign-extended int32. Their sum fits i64.
                Get(index); Get(count); Emit(Op.Or); Literal(0); Emit(Op.Lt); FailIf(3);
                Get(index); Get(count); Emit(Op.Add); Length(); Emit(Op.Gt); FailIf(3);
                Offset(); Get(index); Emit(Op.Add);
            }
            else
            {
                visitChecks.Add(a.Id);
                // Historical ByteAt uses InvalidValue. Bracket syntax first
                // demands a one-byte Slice and therefore reports Bounds.
                Length(); Get(index); Emit(Op.UnsignedGt); Emit(Op.Eqz); FailIf(5);
                if (table is { Length: 0 }) Literal(0); // unreachable, no data section
                else
                {
                    Offset(); Get(index); Emit(Op.Add);
                    if (table is { } data) Read(tableId, data);
                    else Emit(Op.ReadSpanByte);
                }
            }
            Set(dst);
        }

        private void Operation(Activity a, bool proven, int dst, int x, int y)
        {
            if (Writer && (a.Type == "bytes" || a.Name == "ByteCount"))
            {
                MeasureBytes(a, dst, x, y);
                return;
            }
            // The two inputs have already been demanded in source order. Keep
            // these checks at each visit: an iteration can change either bound.
            if (a.Form == Form.Apply && a.Name is "CountAppend" or "CountReplace")
            {
                visitChecks.Add(a.Id);
                Get(x); Literal(0); Emit(Op.Lt); FailIf(5);
                Get(x); Literal(ColumnOperation.MaxCount); Emit(Op.Gt); FailIf(5);
                if (a.Name == "CountAppend")
                {
                    Get(y); Literal(ColumnOperation.MaxCount); Emit(Op.Gt); FailIf(5);
                    Get(x); Get(y); Emit(Op.Gte); FailIf(5);
                    Get(x); Literal(1); Emit(Op.Add);
                }
                else
                {
                    Get(y); Literal(0); Emit(Op.Lt); FailIf(3);
                    Get(y); Get(x); Emit(Op.Gte); FailIf(3);
                    Get(x);
                }
                Set(dst);
                return;
            }
            if (ColumnOperation.TryParse(a.Name, out var operation, out var port))
            {
                if (graph != null) LowerNestedColumn(a, operation, port, dst, y);
                else LowerColumn(a, operation, port, dst, y);
                return;
            }
            if (graph != null && a.Name == "ByteCount" && At(a.Inputs[0]).Type == "bytes")
            {
                WithColumn(a.Inputs[0], handle => { ColumnBytes(handle); Set(dst); });
                return;
            }
            if (a.Name is "ByteCount" or "ByteAt" or "Slice" || program != null && a.Name == "Retain")
            {
                if (a.Name is "ByteAt" or "Slice" && TrySpanAccess(a, dst, x, y)) return;
                TableOperation(a, dst, x, y, At(a.Inputs[0]), a.Name);
                return;
            }
            bool narrow = a.Type == "int";
            if (DynamicChecks && a.Name is "Narrow" or "CastChecked" or "WithBit" or "WithBitEnd" or
                "BitAt" or "BitAtEnd" or "Add" or "Sub" or "Mul" or "Div" or "Mod" or
                "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
                visitChecks.Add(a.Id);
            if (plan.UsesPrimitives && Primitive(a, dst, x, y)) return;

            void Binary(Op op) { Get(x); Get(y); Emit(op); }
            void Bits() { Get(x); if (narrow) { Literal(uint.MaxValue); Emit(Op.And); } }
            switch (a.Name)
            {
                case "Retain": case "Copy": case "Flag": case "Widen": Get(x); break;
                case "Narrow": if (!proven) FitsInt(x, 1); Get(x); break;
                case "Not": Get(x); Emit(Op.Eqz); break;
                case "Truth": case "Nonzero": Get(x); Emit(Op.Eqz); Emit(Op.Eqz); break;
                case "Same": Binary(Op.Eq); break;
                case "Different": Binary(Op.Eq); Emit(Op.Eqz); break;
                case "Less": Binary(Op.Lt); break;
                case "Greater": Binary(Op.Gt); break;
                case "AtMost": Binary(Op.Lte); break;
                case "AtLeast": Binary(Op.Gte); break;
                case "BitAnd": Binary(Op.And); break;
                case "BitOr": Binary(Op.Or); break;
                case "BitXor": Binary(Op.Xor); break;
                case "ConstU64": case "Const64":
                    Get(x); Literal(32); Emit(Op.Shl);
                    Get(y); Literal(uint.MaxValue); Emit(Op.And); Emit(Op.Or);
                    break;
                case "Add": case "Sub": case "Mul":
                    Binary(a.Name == "Add" ? Op.Add : a.Name == "Sub" ? Op.Sub : Op.Mul);
                    Set(dst);
                    if (proven) return;
                    if (narrow) FitsInt(dst, 1); // 32-bit operands always fit in the wider intermediate.
                    else if (a.Name == "Mul")
                    {
                        Get(y); If();
                        Get(y); Literal(-1); Emit(Op.Eq); If();
                        Get(x); Literal(long.MinValue); Emit(Op.Eq); FailIf(1);
                        Else();
                        Get(dst); Get(y); Emit(Op.Div); Get(x); Emit(Op.Eq); Emit(Op.Eqz); FailIf(1);
                        End(); End();
                    }
                    else
                    {
                        // Addition overflows if the result differs in sign from both
                        // inputs. Subtraction requires opposite input signs instead.
                        Get(x); Get(dst); Emit(Op.Xor);
                        Get(y); Get(a.Name == "Add" ? dst : x); Emit(Op.Xor);
                        Emit(Op.And); Literal(0); Emit(Op.Lt); FailIf(1);
                    }
                    return;
                case "Div": case "Mod":
                    var facts = Fact(a.Id);
                    if (!facts.RightNonzero) { Get(y); Emit(Op.Eqz); FailIf(2); }
                    if (facts.Right.Min > -1 || facts.Right.Max < -1 ||
                        facts.Left.Min > (narrow ? int.MinValue : long.MinValue))
                    {
                        // Both operands have already been demanded. A closed positive
                        // divisor and a nonnegative dividend fitting uint give the same
                        // truncating quotient at either width. Keep every other division.
                        if (a.Name == "Div" && !DynamicChecks && plan.Functions.IsEmpty &&
                            facts.Left is { Min: >= 0, Max: <= uint.MaxValue } &&
                            constants.TryGetValue(y, out long d) && d is > 0 and <= int.MaxValue)
                        {
                            Get(x);
                            code.Add(new(Op.SmallQuotient, d));
                        }
                        else Binary(a.Name == "Div" ? Op.Div : Op.Rem);
                        break;
                    }
                    Get(y); Literal(-1); Emit(Op.Eq); If();
                    if (a.Name == "Div")
                    {
                        Get(x); Literal(narrow ? int.MinValue : long.MinValue); Emit(Op.Eq); FailIf(1);
                        Literal(0); Get(x); Emit(Op.Sub);
                    }
                    else Literal(0);
                    Set(dst); Else(); Binary(a.Name == "Div" ? Op.Div : Op.Rem); Set(dst); End();
                    return;
                case "Shr": case "Shl": case "Ushr": case "RotateLeft": case "RotateRight":
                    int width = narrow ? 32 : 64;
                    var count = Fact(a.Id).Right;
                    if (count.Min < 0 || count.Max >= width)
                    {
                        Get(y); Literal(width - 1); Emit(Op.UnsignedLte); Emit(Op.Eqz); FailIf(3);
                    }
                    if (a.Name == "Shr") Binary(Op.Shr);
                    else if (a.Name == "Shl") Binary(Op.Shl);
                    else if (a.Name == "Ushr") { Bits(); Get(y); Emit(Op.Ushr); }
                    else
                    {
                        bool left = a.Name == "RotateLeft";
                        Bits(); Get(y); Emit(left ? Op.Shl : Op.Ushr);
                        Bits(); Literal(width); Get(y); Emit(Op.Sub); Emit(left ? Op.Ushr : Op.Shl);
                        Emit(Op.Or);
                    }
                    if (narrow) Emit(Op.Signed32);
                    break;
                default: throw new InvalidDataException($"GV3010: unsupported operation {a.Name}.");
            }
            Set(dst);
        }
    }
}
