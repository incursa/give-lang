// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

public sealed partial class EntryRunner
{
    // Reuse each linked definition, including its dispatch and field layout.
    // A proof still belongs to one dynamic call path, never to this table.
    private sealed class Body(Plan plan)
    {
        public Plan Plan { get; } = plan;
        public bool ReturnsFields { get; } = Deferred(plan.Steps[plan.Result - 1].Activity.Type);
        private static bool Deferred(string output) => output.StartsWith("record.", StringComparison.Ordinal) ||
            output.StartsWith("iteration.locals.", StringComparison.Ordinal) || Iteration.Locals(output);
        public Instruction[] Code { get; } = new Instruction[plan.Steps.Length + 1];
    }

    private enum Kind { Literal, Select, Require, Observe, Record, Field, Call, Fold, Iterate, IterationResult, Host, Scalar, Primitive }

    private sealed class Instruction(Activity activity, ImmutableArray<int> order, Kind kind, int strict)
    {
        public readonly Activity Activity = activity;
        public readonly ImmutableArray<int> Order = order;
        public readonly Kind Kind = kind;
        public readonly int Strict = strict;
        public readonly bool HasPrerequisites = !order.IsEmpty || !activity.Guards.IsEmpty || !activity.After.IsEmpty;
        public object? Literal;
        public Body? Callee;
        public HostBinding? Binding;
        public string? Name;
        public int Field;
        public bool Reuse;
        public BlockUse Reads;
        public LoopCheckpoints History;
    }

    private Body Prepare()
    {
        var bodies = callees.Values.Append(entry.Plan).Distinct().ToDictionary(p => p, p => new Body(p));
        foreach (var (plan, body) in bodies)
        foreach (var step in plan.Steps)
        {
            var a = step.Activity;
            if (a.Form == Form.Argument) continue;
            var order = step.Predecessors.IsDefault ? ImmutableArray<int>.Empty : step.Predecessors;
            if (step.Previous is int previous) order = order.Insert(0, previous);
            var kind = a.Name switch
            {
                _ when a.Form == Form.Constant => Kind.Literal, "Select" => Kind.Select, "Require" => Kind.Require, "Record" or "BlockState" => Kind.Record,
                "IterationResult" or "BlockResult" => Kind.IterationResult,
                _ when EntryRegistry.IsObservation(a.Name) => Kind.Observe,
                _ when a.Form == Form.Apply && ScalarPlan.FoldName(a.Name) != null => Kind.Fold,
                _ when Iteration.StepName(a.Name) != null => Kind.Iterate,
                _ when a.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                    a.Name.StartsWith("BlockField.", StringComparison.Ordinal) => Kind.Field,
                _ when a.Name.StartsWith("call.", StringComparison.Ordinal) => Kind.Call,
                _ when a.Name.StartsWith("host.", StringComparison.Ordinal) => Kind.Host,
                _ when a.Name.StartsWith("scalar.", StringComparison.Ordinal) => Kind.Scalar,
                _ => Kind.Primitive
            };
            // A call passes references. A projection demands the owner, then
            // just the selected field. Select and Require inspect a predicate.
            int strict = kind switch
            {
                Kind.Call or Kind.Record or Kind.Iterate or Kind.Observe => 0,
                Kind.Field or Kind.Select or Kind.Require or Kind.Fold => 1,
                _ => a.Inputs.Length
            };
            var op = body.Code[a.Id] = new(a, order, kind, strict);
            switch (kind)
            {
                case Kind.Literal: op.Literal = ScalarRunner.Constant(a); break;
                case Kind.Field: (op.Name, op.Field) = fields[a]; break;
                case Kind.Call: op.Callee = bodies[callees[a.Name[5..]]]; break;
                case Kind.Fold:
                    op.Callee = bodies[callees[ScalarPlan.FoldName(a.Name)!]];
                    op.Reuse = CanReuseFoldCarrier(op.Callee.Plan);
                    break;
                case Kind.Iterate:
                    op.Name = Iteration.StepName(a.Name)!;
                    op.Callee = bodies[callees[op.Name]];
                    op.Reuse = ReusableScalarIterationStep(plan, op);
                    op.Reads = StateReads(plan, a.Id);
                    if (entry.Requirements.IsEmpty && library == null && bindings.IsEmpty)
                        op.History = LoopCheckpoints.Analyze(a, op.Callee.Plan, callees, allowText: true);
                    break;
                case Kind.Host: op.Binding = bindings[a.Name]; break;
                case Kind.Scalar: op.Name = a.Name[7..]; break;
            }
        }
        return bodies[entry.Plan];
    }

    // All mutable state is private to an invocation. An unfinished slot
    // records the next edge to inspect instead of allocating an iterator.
    private enum Phase : byte { Order, Guards, After, Inputs, Forward, Folding, Iterating, Walking, Checkpoint, Done }

    private struct Slot
    {
        public object? Value;
        public Failure? Fault;
        public Phase Phase;
        public int Index;
    }

    private sealed class Invocation(Body body, EntryProof? proof, Invocation? caller = null,
        ImmutableArray<int> arguments = default, int owned = 0, bool windowed = false, int? saved = null)
    {
        public readonly Body Body = body;
        public readonly bool Windowed = windowed || caller?.Windowed == true;
        public readonly EntryProof? Proof = proof;
        public readonly SlotStore Slots = new(saved + 1 ?? body.Code.Length, caller != null && body.ReturnsFields);
        private readonly Invocation? parent = caller;
        private readonly ImmutableArray<int> aliases = arguments;
        private readonly int ownedArguments = owned;

        public bool CalledBy(Invocation source) => ReferenceEquals(parent, source);

        // A loop can finish before anyone requests the new fields. The
        // last projection of its input may then settle much later. Clear
        // just the visit's own seed slot. A returned field, fault or alias
        // already lives in its own cell and cannot ask for the seed again.
        public int PendingProjections;
        public void Settled(int id)
        {
            if (PendingProjections != 0 && Body.Code[id] is { Kind: Kind.Field, Activity.Inputs: [1] } &&
                --PendingProjections == 0)
                Slots.ReleaseInput();
        }

        public Demand At(int id)
        {
            var frame = this;
            while (frame.parent != null && id > frame.ownedArguments && id <= frame.aliases.Length)
            {
                id = frame.aliases[id - 1];
                frame = frame.parent;
            }
            return new(frame, id);
        }
    }

    private sealed class DeferredRecord(Invocation owner, ImmutableArray<int> fields)
    {
        public readonly Invocation Owner = owner;
        public readonly ImmutableArray<int> Fields = fields;
        public Slot Completion;
    }

    // A product completion joins its fields using the same continuation
    // stack as a call. Even nested argument chains do not recurse on the CLR.
    private readonly struct Demand(Invocation owner, int id, DeferredRecord? record = null)
    {
        public readonly Invocation Owner = owner;
        public readonly int Id = id;
        public readonly DeferredRecord? Record = record;
        public ref Slot State => ref Record == null ? ref Owner.Slots[Id] : ref Record.Completion;

        public bool Settled => Record == null ? Owner.Slots.Settled(Id) : State.Phase == Phase.Done;

        public bool FromValue(bool frozenLookups = false) => Record == null && Owner.Body.Code[Id].Kind switch
        {
            Kind.Primitive or Kind.Require or Kind.Scalar or Kind.Fold => true,
            Kind.Host => frozenLookups,
            Kind.Field => State.Value is BlockUse.IPrior,
            _ => false
        };
    }

    public object Run(object[] args, CancellationToken token = default) => Run(args, token, null);

    public object Run(object[] args, CancellationToken token, IterationOptions? iterations) =>
        RunCore(args, token, iterations, null);

    private object RunCore(object[] args, CancellationToken token, IterationOptions? iterations, ApplicationLog? recording,
        ComponentExecution? component = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        token.ThrowIfCancellationRequested();
        if (args.Length != entry.Inputs.Length)
            throw new InvalidDataException($"Expected {entry.Inputs.Length} arguments for {entry.Name}.");
        var frame = new Invocation(prepared.Value, Proof);
        var calls = callLimit is int limit ? new Calls(limit) : component?.Calls;
        for (int i = 0; i < args.Length; i++)
            frame.Slots[i + 1] = new() { Phase = Phase.Done,
                Value = component == null ? Snapshot(entry.Inputs[i], args[i]) : PreparedInput(args[i]) };

        recording?.Admit(frame, null, entry.Name, null, null);
        Stack<Demand>? pendingDemands = null;
        Failure? fault = null;
        var session = component?.Session ?? new IterationSession(token, iterations) { IsRecording = recording != null };
        try
        {
            foreach (int root in entry.Plan.Roots)
            {
                SettleDemand(frame.At(root));
                fault ??= frame.Slots[root].Fault;
                if (root == entry.Plan.Result && frame.Slots[root].Value is DeferredRecord result)
                {
                    SettleDemand(new(result.Owner, 0, result));
                    fault ??= result.Completion.Fault;
                }
            }

            void SettleDemand(Demand initial)
            {
                // A completed root needs no continuation stack. A later
                // independent root can still have work in this invocation.
                if (initial.State.Phase == Phase.Done)
                {
                    token.ThrowIfCancellationRequested();
                    return;
                }
                var stack = pendingDemands ??= new(16);
                stack.Push(initial);
                while (stack.TryPeek(out var work))
                {
                    token.ThrowIfCancellationRequested();
                    if (Resume(work, token, session, calls, recording) is { } next)
                    {
                        stack.Push(next);
                        continue;
                    }
                    stack.Pop();
                }
            }
        }
        finally
        {
            if (pendingDemands != null)
                foreach (var demand in pendingDemands)
                    if (demand.State.Value is IterationWork pending) pending.Cursor.Dispose();
        }
        token.ThrowIfCancellationRequested();
        fault?.Throw();
        return Publish(frame.Slots[entry.Plan.Result].Value, token, component != null);
    }

    // All prepared activations, including the ones inside a bounded
    // window, share the same fault, demand and completion rules.
    private Demand? Resume(Demand work, CancellationToken token, IterationSession session, Calls? calls,
        ApplicationLog? recording)
    {
        ref var state = ref work.State;
        if (state.Phase == Phase.Done) return null;
        if (state.Phase == Phase.Checkpoint)
        {
            if (!((LoopHistory<Demand>.Boundary)state.Value!).Read(state.Index, out var field)) return field;
            state = field.State;
            return null;
        }
        bool raised = false;
        try
        {
            if (Advance(work, token, session, calls, recording) is { } next) return next;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or IterationLimitException or EntryCallLimitException) && !token.IsCancellationRequested)
        {
            if (state.Value is IterationWork pending) pending.Cursor.Dispose();
            raised = true;
            state.Fault = Failure.Capture(error, work.FromValue(frozenLookups), session);
            state.Value = null;
        }
        if (recording != null && work.Record == null)
            recording.Add(work.Owner, work.Owner.Body.Plan, work.Id, raised ? "fault" :
                state.Fault != null ? "propagated" : state.Value == null ? "skipped" : "settled");
        state.Phase = Phase.Done;
        if (work.Record == null) work.Owner.Settled(work.Id);
        return null;
    }

    // Settle every admitted predecessor, preserving the first fault.
    // After edges additionally demand every leaf of a returned product.
    private static Demand? Join(Invocation frame, ref Slot state, ImmutableArray<int> edges, int count, bool full)
    {
        while (state.Index < count)
        {
            var dependency = frame.At(edges[state.Index]);
            ref var slot = ref dependency.State;
            if (slot.Phase != Phase.Done) return dependency;
            state.Fault = Failure.Join(state.Fault, slot.Fault);
            if (full && slot.Value is DeferredRecord product)
            {
                if (product.Completion.Phase != Phase.Done) return new(product.Owner, 0, product);
                state.Fault = Failure.Join(state.Fault, product.Completion.Fault);
            }
            state.Index++;
        }
        state.Index = 0;
        return null;
    }


    private sealed class IterationWork(IterationCursor cursor, object seed, bool reuse)
    {
        public readonly IterationCursor Cursor = cursor;
        public readonly bool Reuse = reuse;
        public object State = seed;
        public Invocation? Current;
        public int NextRoot;
    }

    // The int state carries no reference to the step frame. A captured
    // column stays in the caller. Only the current int cell can escape
    // its Copy chain. All step roots settle before the next Array.Clear.
    private static bool ReusableScalarIterationStep(Plan caller, Instruction op)
    {
        var call = op.Activity;
        if (op.Callee is not { } callee) return false;
        var steps = callee.Plan.Steps;
        if (call.Effect != Effect.Pure || call.Type != "int" ||
            call.Inputs.Length < 2 || steps.Length < call.Inputs.Length + 1 ||
            call.Inputs.Any(id => id < 1 || id > caller.Steps.Length) ||
            callee.Plan.Roots is not [var root] || root != callee.Plan.Result ||
            steps.Take(call.Inputs.Length).Any(s => s.Activity.Form != Form.Argument) ||
            steps.Skip(call.Inputs.Length).Any(s => s.Activity.Form == Form.Argument) ||
            steps[0].Activity.Type != "int" ||
            caller.Steps[call.Inputs[1] - 1].Activity.Type != "int") return false;
        string source = caller.Steps[call.Inputs[0] - 1].Activity.Type;
        string item = steps[1].Activity.Type;
        if (!(call.Name.StartsWith("Iterate.", StringComparison.Ordinal) && source == "int" && item == "int" ||
              call.Name.StartsWith("IterateBytes.", StringComparison.Ordinal) && source is "bytes" or "view" && item == "int" ||
              call.Name.StartsWith("IterateText.", StringComparison.Ordinal) && source == "text" && item == "char")) return false;
        int bytesCapture = 0;
        for (int i = 2; i < call.Inputs.Length; i++)
        {
            string type = caller.Steps[call.Inputs[i] - 1].Activity.Type;
            if (type == "bytes" && bytesCapture == 0 &&
                call.Name.StartsWith("Iterate.", StringComparison.Ordinal)) bytesCapture = i + 1;
            else if (type is not ("int" or "bool" or "char")) return false;
            if (steps[i].Activity.Type != type) return false;
        }
        // Plan.Create checks that every input, guard and After points
        // backwards. Each earlier bytes producer has already passed the
        // argument-or-Copy test below, so no alias set is necessary.
        bool IsBytes(int id) => steps[id - 1].Activity.Type == "bytes";
        foreach (var step in steps)
        {
            var a = step.Activity;
            if (a.Effect != Effect.Pure ||
                step.Previous != null || !step.Predecessors.IsDefaultOrEmpty ||
                a.Name.StartsWith("call.", StringComparison.Ordinal) ||
                a.Name.StartsWith("host.", StringComparison.Ordinal) ||
                a.Name.StartsWith("scalar.", StringComparison.Ordinal) ||
                a.Name.StartsWith("Fold", StringComparison.Ordinal) ||
                a.Name.StartsWith("Iterate", StringComparison.Ordinal) ||
                a.Name.StartsWith("Field.", StringComparison.Ordinal) ||
                a.Name.StartsWith("Block", StringComparison.Ordinal) ||
                a.Name is "Record" or "RecordReady" || EntryRegistry.IsObservation(a.Name)) return false;
            foreach (int guard in a.Guards)
                if (IsBytes(Math.Abs(guard))) return false;
            foreach (int predecessor in a.After)
                if (IsBytes(predecessor)) return false;
            if (a.Type == "bytes")
            {
                if (a.Id == bytesCapture && a.Form == Form.Argument) continue;
                if (a is not { Form: Form.Apply, Name: "Copy", Inputs: [var prior] } ||
                    !IsBytes(prior)) return false;
                continue;
            }
            if (a.Type is not ("int" or "bool" or "char" or "iteration.int")) return false;
            if (a.Name.StartsWith("Column", StringComparison.Ordinal))
            {
                if (a is not { Form: Form.Apply, Name: "ColumnGet.int", Type: "int",
                    Inputs: [var sourceId, 2] } || !IsBytes(sourceId)) return false;
                continue;
            }
            foreach (int input in a.Inputs)
                if (IsBytes(input)) return false;
        }
        return true;
    }

    // Ordinary calls pass aliases. Each visit owns state and item but aliases
    // the same outer captures. Settle all roots before considering the next
    // item, even on the final visit or when another root has failed.
    private static Demand? AdvanceLoop(Demand work, Instruction op, ApplicationLog? recording)
    {
        ref var slot = ref work.State;
        var loop = (IterationWork)slot.Value!;
        var body = op.Callee!;
        if (loop.Current is { } visit)
        {
            while (loop.NextRoot < body.Plan.Roots.Length)
            {
                var root = visit.At(body.Plan.Roots[loop.NextRoot]);
                if (root.State.Phase != Phase.Done) return root;
                slot.Fault = Failure.Join(slot.Fault, root.State.Fault);
                loop.NextRoot++;
            }
            if (slot.Fault != null)
            {
                loop.Cursor.Dispose();
                slot.Value = null;
                return null;
            }
            var next = (IterationResult)visit.Slots[body.Plan.Result].Value!;
            if (loop.Cursor.ReleaseState(op.Reads, visit, static (frame, id) => frame.At(id).Settled,
                    static (frame, id) => frame.At(id).State.Value, recording == null, out object? prior))
                visit.Slots[1].Value = prior;
            if (recording == null && next.State is DeferredRecord state)
                visit.Slots.KeepFields(visit, state);
            loop.State = next.State;
            if (next.Stop)
            {
                loop.Cursor.Dispose();
                slot.Value = FinishColumn(loop.State);
                return null;
            }
        }
        if (!loop.Cursor.MoveNext(out object item))
        {
            loop.Cursor.Dispose();
            slot.Value = FinishColumn(loop.State);
            return null;
        }
        // Iteration has no inherited fold facts. The private body keeps all
        // its dynamic checks and starts with a fresh set of memo cells.
        Invocation step;
        if (loop.Reuse && loop.Current is { } previous)
        {
            step = previous;
            step.Slots.Clear();
        }
        else step = new Invocation(body, null, work.Owner, op.Activity.Inputs, owned: 2);
        loop.Current = step;
        step.Slots[1] = new() { Phase = Phase.Done, Value = loop.State };
        step.Slots[2] = new() { Phase = Phase.Done, Value = item };
        if (recording == null && loop.State is DeferredRecord)
            step.PendingProjections = op.Reads.PriorProjections;
        loop.NextRoot = 0;
        recording?.Admit(step, work.Owner, op.Name!, op.Activity.Id, loop.Cursor.Index);
        return step.At(body.Plan.Roots[0]);
    }

    private Demand? Advance(Demand work, CancellationToken token, IterationSession session, Calls? calls, ApplicationLog? recording)
    {
        var frame = work.Owner;
        ref var state = ref work.State;
        if (work.Record is { } record)
            return Join(frame, ref state, record.Fields, record.Fields.Length, true);
        if (state.Phase == Phase.Forward)
        {
            // The selected cell is now settled, even if its value is null.
            var source = (Invocation)state.Value!;
            ref var result = ref source.Slots[state.Index];
            state.Value = result.Value;
            state.Fault = result.Fault;
            // A result that aliases an argument can refer back to this
            // still-active caller. Only retire the new child itself.
            if (recording == null && state.Value is DeferredRecord output && source.CalledBy(frame) &&
                frame.Body.Code[work.Id].Kind == Kind.Call)
                source.Slots.KeepFields(source, output);
            return null;
        }

        var op = frame.Body.Code[work.Id];
        var a = op.Activity;
        if (state.Phase == Phase.Folding) return AdvanceFold(work, op, calls, recording);
        if (state.Phase == Phase.Iterating) return AdvanceLoop(work, op, recording);
        if (state.Phase == Phase.Walking) return AdvanceWindows(work);
        if (!op.HasPrerequisites) state.Phase = Phase.Inputs;
        if (state.Phase == Phase.Order)
        {
            if (!op.Order.IsEmpty && Join(frame, ref state, op.Order, op.Order.Length, false) is { } predecessor)
                return predecessor;
            if (state.Fault != null) return null;
            state.Phase = Phase.Guards;
        }
        if (state.Phase == Phase.Guards)
        {
            while (state.Index < a.Guards.Length)
            {
                int guard = a.Guards[state.Index];
                var test = frame.At(Math.Abs(guard));
                if (test.State.Phase != Phase.Done) return test;
                state.Index++;
                state.Fault = test.State.Fault;
                if (state.Fault != null || ((int)test.State.Value! != 0) != (guard > 0)) return null;
            }
            state.Index = 0;
            state.Phase = Phase.After;
        }
        if (state.Phase == Phase.After)
        {
            if (!a.After.IsEmpty && Join(frame, ref state, a.After, a.After.Length, true) is { } prior) return prior;
            if (state.Fault != null) return null;
            state.Phase = Phase.Inputs;
        }
        if (op.Strict != 0 && Join(frame, ref state, a.Inputs, op.Strict, false) is { } input) return input;
        if (state.Fault != null) return null;

        object Arg(int i) => frame.At(a.Inputs[i]).State.Value!;
        Demand target;
        switch (op.Kind)
        {
            case Kind.Literal:
                state.Value = op.Literal;
                return null;
            case Kind.Select:
                target = frame.At(a.Inputs[(int)Arg(0) == 0 ? 2 : 1]);
                break;
            case Kind.Observe:
                var first = frame.At(a.Inputs[0]);
                if (first.State.Phase != Phase.Done) return first;
                var seen = Observe(a, first.State.Value, first.State.Fault);
                if (!seen.Next)
                {
                    state.Value = seen.Value;
                    state.Fault = seen.Fault;
                    return null;
                }
                target = frame.At(a.Inputs[1]);
                break;
            case Kind.Require:
                if (frame.Proof?.Local.Proven(frame.Body.Plan, work.Id) != true && (int)Arg(0) == 0)
                    throw new ContractException();
                target = frame.At(a.Inputs[1]);
                break;
            case Kind.Record:
                if (state.Value is DeferredRecord carrier)
                {
                    if (!ReferenceEquals(carrier.Owner, frame) ||
                        !carrier.Fields.AsSpan().SequenceEqual(a.Inputs.AsSpan()))
                        throw new InvalidOperationException("Fold carrier belongs to another record occurrence.");
                    carrier.Completion = default;
                }
                else state.Value = new DeferredRecord(frame, a.Inputs);
                return null;
            case Kind.Field:
                var owner = Arg(0);
                if (owner is BlockUse.IPrior previous)
                {
                    // A delayed projection can fail in the deferred Give arithmetic.
                    state.Value = previous;
                    state.Value = previous.Read(op.Field);
                    return null;
                }
                if (owner is FoldRecord folded)
                {
                    state.Value = folded.Fields[op.Field];
                    return null;
                }
                if (owner is PublishedRecord published)
                {
                    state.Value = published.Fields[op.Name!];
                    return null;
                }
                var product = (DeferredRecord)owner;
                target = product.Owner.At(product.Fields[op.Field]);
                break;
            case Kind.IterationResult:
                state.Value = new IterationResult((bool)Arg(0), Arg(1));
                return null;
            case Kind.Fold:
                int count = FoldCount(Arg(0), out var bytes);
                state.Value = new FoldWork(count, bytes, frame.At(a.Inputs[1]));
                state.Phase = Phase.Folding;
                return AdvanceFold(work, op, calls, recording);
            case Kind.Iterate:
                bool range = Iteration.IsRange(a.Name);
                // A range stores the seed between the start and the end
                // but evaluates both bounds before demanding the seed.
                ReadOnlySpan<int> header = range ? [0, 2, 1] : [0, 1];
                foreach (int argument in header)
                {
                    var arg = frame.At(a.Inputs[argument]);
                    if (arg.State.Phase != Phase.Done) return arg;
                    if ((state.Fault = arg.State.Fault) != null) return null;
                }
                if (!op.History.Fields.IsDefault && recording == null)
                {
                    int? end = range ? (int)Arg(2) : null;
                    if (session.GetType() == typeof(IterationSession) &&
                        op.History.Begin(Arg(0), end, Arg(1), session, op.Reads, out var bounds))
                    {
                        var windows = new PreparedHistory(this, frame, op, bounds, session, calls);
                        if (op.History.Root == 0)
                        {
                            state.Value = windows.End(bounds.Last);
                            return null;
                        }
                        state.Value = windows.Start(bounds.Last);
                        state.Phase = Phase.Walking;
                        return AdvanceWindows(work);
                    }
                }
                state.Value = new IterationWork(new(session, op.Name!, Arg(0), range ? (int)Arg(2) : null),
                    StartColumn(op.Callee!.Plan, Arg(1), session), op.Reuse);
                state.Phase = Phase.Iterating;
                return AdvanceLoop(work, op, recording);
            case Kind.Call:
                calls?.Admit();
                if (session is AsyncSession { Schedule: { } schedule } && schedule.Demand(frame, a.Id) is { } call)
                {
                    state.Value = call;
                    return null;
                }
                var callee = new Invocation(op.Callee!, frame.Proof?.Calls.GetValueOrDefault(work.Id), frame, a.Inputs);
                recording?.Admit(callee, frame, a.Name[5..], work.Id, null);
                target = callee.At(callee.Body.Plan.Result);
                break;
            case Kind.Host:
                calls?.Admit();
                state.Value = InvokeHost(frame, a, op.Binding!, token, session);
                return null;
            case Kind.Scalar:
                calls?.Admit();
                state.Value = CompositionRunner.Execute(library!, op.Name!, a.Inputs.IsEmpty ? null : Arg(0),
                    token, frame.Proof?.Scalars.GetValueOrDefault(work.Id), session);
                return null;
            default:
                object x = Arg(0);
                object? y = a.Inputs.Length > 1 ? Arg(1) : null;
                object? z = a.Inputs.Length == 3 ? Arg(2) : null;
                bool proven = a.Name is "Add" or "Sub" or "Mul" or "Narrow" &&
                    frame.Proof?.Local.Proven(frame.Body.Plan, work.Id) == true;
                state.Value = x is LinearColumn column ? column.Update(a, y, z, session) :
                    ScalarRunner.Primitive(a, x, y, z, session, proven, frame.Body.Plan);
                return null;
        }
        if (target.State.Phase == Phase.Done)
        {
            state.Value = target.State.Value;
            state.Fault = target.State.Fault;
            return null;
        }
        state.Phase = Phase.Forward;
        state.Value = target.Owner;
        state.Index = target.Id;
        return target;
    }

    private object InvokeHost(Invocation frame, Activity a, HostBinding binding, CancellationToken token, IterationSession session)
    {
        var values = new object[a.Inputs.Length];
        for (int i = 0; i < values.Length; i++)
            values[i] = Snapshot(binding.Contract.Inputs[i], frame.At(a.Inputs[i]).State.Value);
        token.ThrowIfCancellationRequested();
        if (session is AsyncSession asyncSession) return asyncSession.Invoke(a, binding, values);
        return effects.Invoke(binding, token, () =>
        {
            var value = host!(binding, values);
            token.ThrowIfCancellationRequested();
            return Snapshot(a.Type, value);
        });
    }
}
