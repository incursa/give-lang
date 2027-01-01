// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.Runtime;

namespace Monad.MapExecution;

public sealed class EntryCallLimitException : Exception
{
    internal EntryCallLimitException(int limit)
        : base($"Request attempted call {(long)limit + 1}, exceeding --call-limit {limit}.") { }
}

/// <summary>Synchronous execution of a linked entry. Frames are private to each call.
/// Ordered callbacks in one application share an effect domain.</summary>
public sealed partial class EntryRunner
{
    // Charge only a dispatch that actually occurs, once per invocation.
    // Completion and fault handlers cannot recover a host quota refusal.
    internal class Calls(int limit)
    {
        private int admitted;
        internal virtual void Admit()
        {
            if (admitted >= limit) throw new EntryCallLimitException(limit);
            admitted++;
        }
    }
    private readonly int? callLimit;
    private readonly EntryRegistry definitions;
    private readonly EntrySummary entry;
    private readonly RecordLayout? resultLayout;
    private readonly ImmutableDictionary<string, Plan> callees;
    private readonly ImmutableDictionary<string, HostBinding> bindings;
    private readonly Func<HostBinding, object[], object>? host;

    private readonly EffectDomain effects;
    private readonly ScalarComposition? library;
    private readonly Dictionary<Activity, (string Name, int Index)> fields = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(Plan, int), BlockUse>? stateReads;
    private readonly Lazy<EntryProof> proof;
    private readonly Lazy<Body> prepared;
    public EntryProof Proof => proof.Value;

    public EntryRunner(LinkedEntry entry, Func<HostBinding, object[], object> host, EffectDomain? effects = null)
        : this(entry, host, effects, 65536) { }

    public EntryRunner(LinkedEntry entry, Func<HostBinding, object[], object> host, EffectDomain? effects,
        int specializationSlots, int? callLimit = null)
        : this(entry, effects, specializationSlots, callLimit, host ?? throw new ArgumentNullException(nameof(host))) { }

    // The async facade never exposes the embedded synchronous runner. Both
    // front doors revalidate the same authority, plans and receiver identities.
    internal EntryRunner(LinkedEntry entry, EffectDomain? effects, int specializationSlots, int? callLimit,
        Func<HostBinding, object[], object>? synchronous)
        : this(Verify(entry, specializationSlots, callLimit), effects, specializationSlots, callLimit, synchronous) { }

    private static (EntryRegistry Registry, EntrySummary Root, LinkedEntry? Link) Verify(
        LinkedEntry entry, int specializationSlots, int? callLimit)
    {
        if (callLimit is < 0) throw new ArgumentOutOfRangeException(nameof(callLimit));
        if (specializationSlots is < 0 or > 1048576) throw new ArgumentOutOfRangeException(nameof(specializationSlots));
        ArgumentNullException.ThrowIfNull(entry);
        // LinkedEntry is a public record. Derive all authority and signatures again from
        // the immutable Plans, including unused slots, before admitting any callback.
        var linked = EntryRegistry.Revalidate(entry, out var registry);
        return (registry, linked.Entry, linked);
    }

    // Only the compiler can request this non-exported value. Validate the
    // complete graph (including unused operations) without authorizing a
    // record result, constructing a public link or dispatching any host.
    internal static object EvaluatePrivateConstant(ImmutableArray<NamedPlan> definitions,
        string name, string output, CancellationToken token, CheckedWorkMeter meter, CheckedEntryTrace? trace)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(meter);
        var registry = new EntryRegistry(definitions);
        var root = registry.Analyze(name);
        var (_, layout, owner) = RecordLayout.Ports(output).First();
        if (!root.Inputs.IsEmpty || !root.Requirements.IsEmpty || root.Output != output ||
            !layout.HasUnitOverrides || owner != "@unit." + name[..name.LastIndexOf('.')] ||
            definitions.Any(d => d.Plan.Steps.Any(s => s.Activity.Effect != Effect.Pure ||
                s.Activity.Name.StartsWith("host.", StringComparison.Ordinal))))
            throw new InvalidDataException("Expected a closed, pure private record initializer.");
        var evaluator = new EntryRunner((registry, root, null), null, 0, null, null);
        return evaluator.RunCheckedCore([], token, null, meter, null, trace);
    }

    private EntryRunner((EntryRegistry Registry, EntrySummary Root, LinkedEntry? Link) verified,
        EffectDomain? effects, int specializationSlots, int? callLimit, Func<HostBinding, object[], object>? synchronous)
    {
        var (registry, root, linked) = verified;
        this.callLimit = callLimit;
        definitions = registry;
        entry = root;
        library = linked?.Library;
        if (root.Output.StartsWith("record.", StringComparison.Ordinal))
            resultLayout = RecordLayout.Ports(root.Output).First().Layout;
        proof = new(() => registry.Prove(root.Name, specializationSlots));
        prepared = new(Prepare);
        host = synchronous;
        bindings = linked?.Bindings ?? ImmutableDictionary<string, HostBinding>.Empty;
        this.effects = linked == null ? new EffectDomain() : EffectDomain.Shared(linked.Application, effects);
        this.effects.Register(bindings.Values);
        callees = root.Dependencies.ToImmutableDictionary(d => d.Name, d => d.Plan, StringComparer.Ordinal);
        foreach (var plan in callees.Values)
            if (FindLinearUpdate(plan) is { } match) (columnLoops ??= new()).TryAdd(plan, match);
        foreach (var plan in callees.Values.Append(root.Plan))
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (Iteration.Locals(a.Type) && Iteration.StepName(a.Name) is { } name)
                (stateReads ??= [])[(plan, a.Id)] = BlockUse.Analyze(plan, a, callees[name]);
            if (a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            {
                fields[a] = (a.Name, int.Parse(a.Name.AsSpan(11), System.Globalization.CultureInfo.InvariantCulture));
                continue;
            }
            if (!a.Name.StartsWith("Field.", StringComparison.Ordinal)) continue;
            int offset = int.Parse(a.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture);
            var shape = RecordLayout.Ports(plan.Steps[a.Inputs[0] - 1].Activity.Type).First().Layout;
            int index = shape.FieldAtOffset(offset);
            fields[a] = (shape.Fields[index].Name, index);
        }
    }

    private BlockUse StateReads(Plan plan, int id) =>
        stateReads != null && stateReads.TryGetValue((plan, id), out var reads) ? reads : default;

    private class Cell
    {
        public object? Value;
        public Failure? Fault;
        public bool ValueOrigin, Windowed;
        private CheckedFrame? source;
        private int slot;
        public IEnumerator<Cell>? Work;
        public bool Pending => source != null || Work != null;
        public void Defer(CheckedFrame frame, int id) => (source, slot) = (frame, id);
        public IEnumerator<Cell>? Start()
        {
            if (source == null || Work != null) return Work;
            Work = source.Open(slot, this);
            return Work;
        }
        public void Finish()
        {
            var frame = source;
            source = null;
            Work = null;
            frame?.Done();
        }
    }

    // A product holds invocation-local cells. Projection can ask for one
    // child. A success dependency on the product waits for all children.
    // The memoized completion cell uses the same iterative scheduler as calls.
    private sealed class Product(Cell[] fields, bool windowed = false)
    {
        public Cell[] Fields { get; } = fields;
        private Cell? completion;
        public Cell Completion => CompleteFields(false);
        public Cell CompleteFields(bool siblings)
        {
            if (completion != null) return completion;
            completion = new() { Windowed = windowed };
            completion.Work = Complete(completion, siblings);
            return completion;
        }

        private IEnumerator<Cell> Complete(Cell result, bool siblings)
        {
            if (siblings && Fields.Length > 1) yield return new Siblings(Fields, whole: true);
            foreach (var field in Fields)
            {
                yield return field;
                result.Fault = Failure.Join(result.Fault, field.Fault);
                if (field.Value is Product nested)
                {
                    yield return nested.CompleteFields(siblings);
                    result.Fault = Failure.Join(result.Fault, nested.Completion.Fault);
                }
            }
        }
    }

    // Keep the iterator-based reference scheduler independent of the prepared
    // interpreter. It does not construct proofs or access prepared instructions.
    public object RunChecked(object[] args, CancellationToken token = default) => RunChecked(args, token, null);

    public object RunChecked(object[] args, CancellationToken token, IterationOptions? iterations) =>
        RunChecked(args, token, iterations, null);

    public object RunChecked(object[] args, CancellationToken token, IterationOptions? iterations, CheckedWorkMeter? meter) =>
        RunCheckedCore(args, token, iterations, meter, null);

    private object RunCheckedCore(object[] args, CancellationToken token, IterationOptions? iterations,
        CheckedWorkMeter? meter, FailureLog? evidence, CheckedEntryTrace? recording = null,
        ComponentExecution? component = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        token.ThrowIfCancellationRequested();
        if (args.Length != entry.Inputs.Length)
            throw new InvalidDataException($"Expected {entry.Inputs.Length} arguments for {entry.Name}.");
        var parameters = new Cell[args.Length];
        for (int i = 0; i < args.Length; i++)
            parameters[i] = new() { Value = component == null ? Snapshot(entry.Inputs[i], args[i]) : CheckedInput(args[i]) };

        if (meter != null && (!bindings.IsEmpty || library != null))
            throw new InvalidOperationException("Work metering requires a closed entry without host bindings or a separate scalar composition.");
        var session = component?.Session ?? new IterationSession(token, iterations)
        {
            Meter = meter, IsRecording = recording != null || evidence != null
        };
        var slots = Frame(entry.Plan, parameters, token, session,
            callLimit is int limit ? new Calls(limit) : component?.Calls, evidence, recording: recording);
        Failure? fault = null;
        // Drain independent completion obligations even if the result fails.
        foreach (int root in entry.Plan.Roots)
        {
            Settle(slots[root], token, session);
            fault ??= slots[root].Fault;
            if (root == entry.Plan.Result && slots[root].Value is Product result)
            {
                Settle(result.Completion, token, session);
                fault ??= result.Completion.Fault;
            }
        }
        token.ThrowIfCancellationRequested();
        if (fault != null) evidence?.Select(fault);
        fault?.Throw();
        var value = slots[entry.Plan.Result].Value;
        // Charge each leaf before making the first mutable host snapshot.
        // One value may appear in a large number of record fields.
        long payload = 0;
        if (meter != null)
        {
            if (resultLayout == null) meter.Output(entry.Output, value, ref payload);
            else Reserve(resultLayout, value);
        }
        return Publish(value, token, component != null);

        void Reserve(RecordLayout layout, object? owner)
        {
            token.ThrowIfCancellationRequested();
            if (owner is not Product product)
                throw new InvalidDataException($"Missing checked record '{layout.Name}'.");
            for (int i = 0; i < layout.Fields.Length; i++)
            {
                var field = layout.Fields[i];
                var item = product.Fields[i].Value;
                if (field.Child != null) Reserve(field.Child, item);
                else meter!.Output(field.Type, item, ref payload);
            }
        }
    }

    // An unused branch has no cells. A field returned in a product or an
    // argument passed to another invocation gets its own identity, but it
    // needs a continuation only if a caller actually requests its value.
    private sealed class CheckedFrame(EntryRunner runner, Plan plan, CancellationToken token,
        IterationSession session, Calls? calls, FailureLog? evidence, EvidenceCell? caller, string method,
        CheckedEntryTrace? recording, int iteration)
    {
        private readonly Cell?[] cells = new Cell[plan.Steps.Length + 1];

        // Arguments are a verified prefix. The iteration cursor reuses its
        // argument vector, so keep the original cells, not the vector.
        public void Supply(Cell[] parameters)
        {
            arguments = parameters.Length;
            Array.Copy(parameters, 0, cells, 1, arguments);
        }
        public bool Windowed => session.Replay != null;
        public bool Settled(int id) => cells[id] is { Pending: false };
        public Cell this[int id]
        {
            get
            {
                var cell = cells[id] ??= Create(id);
                if (cell == Retired) throw new InvalidOperationException("Demand for a retired activity.");
                return cell;
            }
        }

        private Cell Create(int id)
        {
            var cell = recording != null
                ? new RecordedCell(recording, method, iteration, plan.Steps[id - 1].Activity)
                : evidence == null ? new Cell() : new EvidenceCell(evidence, caller, method, id);
            cell.Windowed = Windowed;
            cell.Defer(this, id);
            return cell;
        }

        private int active;
        private int arguments;
        private bool returned;
        private static readonly Cell Retired = new();

        public IEnumerator<Cell> Open(int id, Cell cell)
        {
            active++;
            return runner.Evaluate(plan, plan.Steps[id - 1], this, cell, token, session, calls);
        }

        public void Done()
        {
            if (--active == 0 && returned) Trim();
        }

        // Other invocations capture cells directly. Once all roots have
        // returned, only the remaining local continuations can still read
        // this vector by index. Drop edges from completed work without
        // changing a cell held by a caller, an alias or a returned product.
        public void Returned()
        {
            if (session is AsyncSession || cells.Length < 9) return;
            returned = true;
            if (active == 0) Trim();
        }

        private void Trim()
        {
            Span<bool> live = cells.Length <= Plan.MaxActivities + 1 ? stackalloc bool[cells.Length] : new bool[cells.Length];
            live.Clear();
            for (int id = cells.Length - 1; id > arguments; id--)
            {
                if (cells[id] is { Pending: true }) live[id] = true;
                else if (!live[id] || cells[id] != null) continue;
                var step = plan.Steps[id - 1];
                if (step.Previous is int previous) live[previous] = true;
                if (!step.Predecessors.IsDefault)
                    foreach (int prior in step.Predecessors) live[prior] = true;
                var a = step.Activity;
                foreach (int guard in a.Guards) live[Math.Abs(guard)] = true;
                foreach (int prior in a.After) live[prior] = true;
                foreach (int input in a.Inputs) live[input] = true;
            }
            for (int id = 1; id < cells.Length; id++)
                if (!live[id] && cells[id] != null) cells[id] = Retired;
        }
    }

    private CheckedFrame Frame(Plan plan, Cell[] parameters, CancellationToken token, IterationSession session, Calls? calls,
        FailureLog? evidence = null, EvidenceCell? caller = null, string? method = null,
        CheckedEntryTrace? recording = null, int iteration = -1)
    {
        // Quotas describe the program independently of cell allocation.
        session.Meter?.Charge(new(plan.Steps.Length, 0, 0));
        var frame = new CheckedFrame(this, plan, token, session, calls, evidence, caller, method ?? entry.Name,
            recording is { Truncated: false } ? recording : null, iteration);
        frame.Supply(parameters);
        return frame;
    }

    // Explicit continuation stack: nesting calls and long chains of lazy arguments
    // must not consume the CLR call stack. Validated Plans and definitions are acyclic.
    private static void Settle(Cell root, CancellationToken token, IterationSession session)
    {
        // Arguments and already drained completion roots have no work.
        // The caller still joins their faults and visits every other root.
        if (!root.Pending)
        {
            token.ThrowIfCancellationRequested();
            return;
        }
        var stack = new Stack<Cell>();
        stack.Push(root);
        try
        {
            while (stack.TryPeek(out var cell))
            {
                token.ThrowIfCancellationRequested();
                if (AdvanceCell(cell, token, session) is { } next)
                {
                    if (next.Pending) stack.Push(next);
                    continue;
                }
                stack.Pop();
            }
        }
        finally
        {
            // A caller can be suspended in a step when its token is cancelled.
            foreach (var cell in stack) cell.Work?.Dispose();
        }
    }

    private static Cell? AdvanceCell(Cell cell, CancellationToken token, IterationSession session)
    {
        if (cell.Start() is not { } work) return null;
        try
        {
            if (work.MoveNext()) return work.Current;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or IterationLimitException or EntryCallLimitException or CheckedWorkLimitException) && !token.IsCancellationRequested)
        {
            cell.Fault = Failure.Capture(error, cell.ValueOrigin, session);
            if (cell is RecordedCell failed) failed.Error = ScalarRunner.Classify(error);
            if (cell is EvidenceCell origin) origin.Log.Record(origin, error);
        }
        cell.Finish();
        if (cell is RecordedCell recorded) recorded.Observe();
        return null;
    }

    // Every active step can suspend on another field or call. Keep only
    // the cursor for the operation in progress. In particular a projection
    // never needs storage for a loop cursor, a host call or its arguments.
    private IEnumerator<Cell> Evaluate(Plan plan, Step step, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls)
    {
        var a = step.Activity;
        if (step.Previous != null || !step.Predecessors.IsDefaultOrEmpty || !a.Guards.IsEmpty || !a.After.IsEmpty)
            return Ordered(plan, step, slots, cell, token, session, calls);
        return Operation(plan, a, slots, cell, token, session, calls);
    }

    private IEnumerator<Cell> Ordered(Plan plan, Step step, CheckedFrame slots, Cell cell, CancellationToken token, IterationSession session, Calls? calls)
    {
        var a = step.Activity;
        if (session is AsyncSession && !step.Predecessors.IsDefaultOrEmpty)
        {
            var order = step.Previous is int first ? step.Predecessors.Insert(0, first) : step.Predecessors;
            if (order.Length > 1) yield return new Siblings(slots, order);
        }
        if (step.Previous is int previous)
        {
            yield return slots[previous];
            cell.Fault = slots[previous].Fault;
        }
        if (!step.Predecessors.IsDefault)
            foreach (int prior in step.Predecessors)
            {
                yield return slots[prior];
                cell.Fault = Failure.Join(cell.Fault, slots[prior].Fault);
            }
        if (cell.Fault != null) yield break;
        foreach (int guard in a.Guards)
        {
            var predicate = slots[Math.Abs(guard)];
            yield return predicate;
            cell.Fault = predicate.Fault;
            if (cell.Fault != null || ((int)predicate.Value! != 0) != (guard > 0)) yield break;
        }
        if (session is AsyncSession && a.After.Length > 1)
            yield return new Siblings(slots, a.After, whole: true);
        foreach (int prior in a.After)
        {
            yield return slots[prior];
            cell.Fault = Failure.Join(cell.Fault, slots[prior].Fault);
            if (slots[prior].Value is Product required)
            {
                yield return required.CompleteFields(session is AsyncSession);
                cell.Fault = Failure.Join(cell.Fault, required.Completion.Fault);
            }
        }
        if (cell.Fault != null) yield break;

        using var work = Operation(plan, a, slots, cell, token, session, calls);
        while (work.MoveNext()) yield return work.Current;
    }

    private IEnumerator<Cell> Operation(Plan plan, Activity a, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls)
    {
        if (a.Form is Form.Constant or Form.Select || a.Name == "Require" || EntryRegistry.IsObservation(a.Name))
            return Choose(a, slots, cell, session);
        if (a.Name is "Record" or "BlockState") return Construct(a, slots, cell);
        if (fields.TryGetValue(a, out var field)) return Project(a, slots, cell, field);
        if (a.Form == Form.Apply && ScalarPlan.FoldName(a.Name) is { } fold)
            return Fold(a, slots, cell, token, session, calls, fold);
        if (Iteration.StepName(a.Name) is { } target)
            return Iterate(plan, a, slots, cell, token, session, calls, target);
        if (a.Name.StartsWith("call.", StringComparison.Ordinal))
            return Call(a, slots, cell, token, session, calls);
        return Apply(plan, a, slots, cell, token, session, calls);
    }

    private static IEnumerator<Cell> Choose(Activity a, CheckedFrame slots, Cell cell, IterationSession session)
    {
        Cell result;
        if (a.Form == Form.Constant)
        {
            if (session.Meter != null && (a.Bytes != null || a.Text != null) && session.FirstUse(a))
                session.Meter.Charge(new(0, 0, a.Bytes?.Length ?? System.Text.Encoding.UTF8.GetByteCount(a.Text!)));
            cell.Value = ScalarRunner.Constant(a);
            yield break;
        }
        if (a.Form == Form.Select)
        {
            var test = slots[a.Inputs[0]];
            yield return test;
            cell.Fault = test.Fault;
            if (cell.Fault != null) yield break;
            result = slots[a.Inputs[(int)test.Value! == 0 ? 2 : 1]];
        }
        else if (a.Name == "Require")
        {
            var predicate = slots[a.Inputs[0]];
            yield return predicate;
            if ((cell.Fault = predicate.Fault) != null) yield break;
            cell.ValueOrigin = true;
            if ((int)predicate.Value! == 0) throw new ContractException();
            result = slots[a.Inputs[1]];
        }
        else
        {
            var first = slots[a.Inputs[0]];
            yield return first;
            var seen = Observe(a, first.Value, first.Fault);
            if (!seen.Next)
            {
                cell.Value = seen.Value;
                cell.Fault = seen.Fault;
                yield break;
            }
            result = slots[a.Inputs[1]];
        }
        yield return result;
        cell.Fault = result.Fault;
        cell.Value = result.Value;
    }

    private static Cell[] Capture(Activity a, CheckedFrame slots)
    {
        var fields = new Cell[a.Inputs.Length];
        for (int i = 0; i < fields.Length; i++) fields[i] = slots[a.Inputs[i]];
        return fields;
    }

    private static IEnumerator<Cell> Construct(Activity a, CheckedFrame slots, Cell cell)
    {
        cell.Value = new Product(Capture(a, slots), slots.Windowed);
        yield break;
    }

    private static IEnumerator<Cell> Project(Activity a, CheckedFrame slots, Cell cell, (string Name, int Index) field)
    {
        var owner = slots[a.Inputs[0]];
        yield return owner;
        if ((cell.Fault = owner.Fault) != null) yield break;
        if (owner.Value is BlockUse.IPrior prior)
        {
            cell.ValueOrigin = true;
            cell.Value = prior.Read(field.Index);
            yield break;
        }
        if (owner.Value is PublishedRecord published)
        {
            cell.Value = published.Fields[field.Name];
            yield break;
        }
        var result = ((Product)owner.Value!).Fields[field.Index];
        yield return result;
        cell.Fault = result.Fault;
        cell.Value = result.Value;
    }

    private IEnumerator<Cell> Fold(Activity a, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls, string fold)
    {
        var source = slots[a.Inputs[0]];
        yield return source;
        if ((cell.Fault = source.Fault) != null) yield break;
        cell.ValueOrigin = true;
        int count = FoldCount(source.Value!, out var bytes);
        var callee = callees[fold];
        var current = slots[a.Inputs[1]];
        for (int i = 0; ; i++)
        {
            yield return current;
            if ((cell.Fault = current.Fault) != null) yield break;
            // Product.Completion drains independent obligations. A fold
            // instead stops at the first failing leaf, even on its seed.
            if (current.Value is Product product)
                foreach (var field in product.Fields)
                {
                    yield return field;
                    if ((cell.Fault = field.Fault) != null) yield break;
                }
            if (i == count)
            {
                cell.Value = current.Value;
                yield break;
            }
            // The checked work meter limits builds independently of the
            // ordinary iteration cursor and its request-local quota.
            calls?.Admit();
            session.Meter?.Charge(new(0, 1, 0));
            var caller = cell as EvidenceCell;
            var item = new Cell { Value = bytes == null ? i : bytes[i] };
            current = Frame(callee, [current, item], token, session, calls,
                caller?.Log, caller, fold, (cell as RecordedCell)?.Recording, i)[callee.Result];
        }
    }

    private IEnumerator<Cell> Iterate(Plan plan, Activity a, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls, string target)
    {
        var source = slots[a.Inputs[0]];
        yield return source;
        if ((cell.Fault = source.Fault) != null) yield break;
        int? end = null;
        if (Iteration.IsRange(a.Name))
        {
            var bound = slots[a.Inputs[2]];
            yield return bound;
            if ((cell.Fault = bound.Fault) != null) yield break;
            end = (int)bound.Value!;
        }
        var seed = slots[a.Inputs[1]];
        yield return seed;
        if ((cell.Fault = seed.Fault) != null) yield break;
        var callee = callees[target];
        var reads = StateReads(plan, a.Id);
        if (LoopCheckpoints.Candidate(source.Value, end) && session.GetType() == typeof(IterationSession) &&
            session.Replay == null && entry.Requirements.IsEmpty && library == null && bindings.IsEmpty)
        {
            var proof = LoopCheckpoints.Analyze(a, callee, callees, allowText: true);
            if (proof.Begin(source.Value!, end, seed.Value!, session, reads, out var bounds))
            {
                var windows = new CheckedHistory(this, callee, proof, Capture(a, slots), bounds, session, calls);
                if (proof.Root == 0) cell.Value = windows.End(bounds.Last);
                else
                {
                    var walk = windows.Start(bounds.Last);
                    Cell dependency;
                    while (!walk.Advance(out dependency)) yield return dependency;
                    cell.Value = walk.Result;
                    if (walk.Result == null) cell.Fault = dependency.Fault;
                }
                yield break;
            }
        }
        object state = StartColumn(callee, seed.Value!, session);
        using var cursor = new IterationCursor(session, target, source.Value!, end);
        var parameters = new Cell[a.Inputs.Length];
        for (int i = 2; i < parameters.Length; i++) parameters[i] = slots[a.Inputs[i]];
        while (cursor.MoveNext(out object item))
        {
            parameters[0] = new() { Value = state };
            parameters[1] = new() { Value = item };
            var body = Frame(callee, parameters, token, session, calls, method:target,
                recording:(cell as RecordedCell)?.Recording, iteration:cursor.Index);
            if (session is AsyncSession && callee.Roots.Length > 1)
                yield return new Siblings(body, callee.Roots);
            foreach (int root in callee.Roots)
            {
                yield return body[root];
                cell.Fault = Failure.Join(cell.Fault, body[root].Fault);
            }
            if (cell.Fault != null) yield break;
            var next = (IterationResult)body[callee.Result].Value!;
            // This fresh first parameter belongs to the current visit.
            // Do not edit any caller cell, including a shared seed.
            if (cursor.ReleaseState(reads, body, static (cells, id) => cells.Settled(id),
                    static (cells, id) => cells[id].Value,
                    session.Meter == null && cell is not (RecordedCell or EvidenceCell), out object? prior))
                body[1].Value = prior;
            state = next.State;
            if (state is Product) body.Returned();
            if (next.Stop) break;
        }
        cell.Value = FinishColumn(state);
    }

    private IEnumerator<Cell> Call(Activity a, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls)
    {
        // The registry permits only pure callees, hence a single result root.
        calls?.Admit();
        if (session is AsyncSession { Schedule: { } schedule } && schedule.Demand(slots, a.Id) is { } call)
        {
            cell.ValueOrigin = true;
            cell.Value = call;
            yield break;
        }
        string name = a.Name[5..];
        var callee = callees[name];
        var caller = cell as EvidenceCell;
        var child = Frame(callee, Capture(a, slots), token, session, calls,
            caller?.Log, caller, name, (cell as RecordedCell)?.Recording,
            (cell as RecordedCell)?.Iteration ?? -1);
        var result = child[callee.Result];
        yield return result;
        if (result.Value is Product) child.Returned();
        cell.Fault = result.Fault;
        cell.Value = result.Value;
    }

    private IEnumerator<Cell> Apply(Plan plan, Activity a, CheckedFrame slots, Cell cell,
        CancellationToken token, IterationSession session, Calls? calls)
    {
        if (session is AsyncSession && a.Inputs.Length > 1)
            yield return new Siblings(slots, a.Inputs);
        foreach (int input in a.Inputs)
        {
            yield return slots[input];
            cell.Fault = Failure.Join(cell.Fault, slots[input].Fault);
        }
        if (cell.Fault != null) yield break;
        if (a.Name.StartsWith("host.", StringComparison.Ordinal))
        {
            var binding = bindings[a.Name];
            var values = new object[a.Inputs.Length];
            for (int i = 0; i < values.Length; i++)
                values[i] = Snapshot(binding.Contract.Inputs[i], slots[a.Inputs[i]].Value);
            token.ThrowIfCancellationRequested();
            calls?.Admit();
            cell.ValueOrigin = frozenLookups;
            cell.Value = session is AsyncSession asyncSession
                ? asyncSession.Invoke(a, binding, values)
                : effects.Invoke(binding, token, () =>
            {
                var value = host!(binding, values);
                token.ThrowIfCancellationRequested();
                return Snapshot(a.Type, value);
            });
        }
        else if (a.Name.StartsWith("scalar.", StringComparison.Ordinal))
        {
            calls?.Admit();
            cell.ValueOrigin = true;
            cell.Value = CompositionRunner.Execute(library!, a.Name[7..],
                a.Inputs.IsEmpty ? null : slots[a.Inputs[0]].Value, token, null, session);
        }
        else
        {
            cell.ValueOrigin = true;
            var x = slots[a.Inputs[0]].Value!;
            var y = a.Inputs.Length > 1 ? slots[a.Inputs[1]].Value : null;
            object? z = a.Inputs.Length == 3 ? slots[a.Inputs[2]].Value : null;
            if (cell is RecordedCell observed && x is int left && y is int right)
                observed.Operands = FormattableString.Invariant($"{left}, {right}");
            cell.Value = a.Name is "IterationResult" or "BlockResult" ? new IterationResult((bool)x, y!) :
                x is LinearColumn column ? column.Update(a, y, z, session) :
                ScalarRunner.Primitive(a, x, y, z, session, owner: plan);
        }
    }

    // Only the published result crosses the host boundary. Both schedulers
    // have already settled its fields and drained independent roots. Only
    // validated layout depth (at most 32), never call depth, recurses here.
    private object Publish(object? value, CancellationToken token, bool component = false)
    {
        if (value is TextPieces text) value = text.Flatten(token);
        if (value is BytePieces packet) return packet.ToArray(token);
        if (resultLayout == null) return component ? value! : Snapshot(entry.Output, value);
        return Copy(resultLayout, value);

        object Copy(RecordLayout layout, object? owner)
        {
            var values = component ? null : new Dictionary<string, object>(layout.Fields.Length, StringComparer.Ordinal);
            var cells = component ? new object[layout.Fields.Length] : null;
            for (int i = 0; i < layout.Fields.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var field = layout.Fields[i];
                object? item = owner switch
                {
                    Product product => product.Fields[i].Value,
                    FoldRecord folded => folded.Fields[i],
                    DeferredRecord record => record.Owner.At(record.Fields[i]).State.Value,
                    _ => throw new InvalidDataException($"Missing owned record '{layout.Name}'.")
                };
                if (field.Child != null) item = Copy(field.Child, item);
                else if (item is TextPieces parts) item = parts.Flatten(token);
                if (cells != null && item is BytePieces data) item = data.ToArray(token);
                if (cells != null) cells[i] = item ?? throw new InvalidDataException("Missing component field.");
                else values!.Add(field.Name, field.Child != null ? item! : Snapshot(field.Type, item));
            }
            token.ThrowIfCancellationRequested();
            return cells != null ? new ComponentRow(cells) : new PublishedRecord(layout.Name, values!.AsReadOnly());
        }
    }

    private static object Snapshot(string type, object? value) =>
        ScalarRunner.Snapshot(type, value) ??
            throw new InvalidDataException($"Expected {type} at entry or host boundary.");
}
