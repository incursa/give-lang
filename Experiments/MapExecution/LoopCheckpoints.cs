// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.MapExecution;

internal readonly record struct LoopCheckpoints(ImmutableArray<int> Fields, int Root, int Width, bool VariableWork,
    Lazy<ImmutableArray<FirstInput?>>? First)
{
    // BlockState contains only scalar slots. The terminal itself has no
    // ordering edges. A literal false stop lets us defer even the visits.
    // Other tests still run in order, including all their dependencies.
    internal static LoopCheckpoints Analyze(Activity call, Plan body,
        IReadOnlyDictionary<string, Plan> definitions, bool allowText = false)
    {
        bool text = allowText && call.Name.StartsWith("IterateText.", StringComparison.Ordinal);
        if (!Iteration.Locals(call.Type) ||
            !(text || call.Name.StartsWith("Iterate.", StringComparison.Ordinal) || Iteration.IsRange(call.Name)) ||
            body.Roots is not [var root] || root != body.Result ||
            Plain(root) is not { Name: "BlockResult", Inputs: [var stop, var state] } ||
            Plain(state) is not { Name: "BlockState" } tuple) return default;
        bool fixedLength = Plain(stop) is { Name: "Truth", Inputs: [var literal] } &&
            Plain(literal) is { Form: Form.Constant, Type: "int", Literal: 0 };
        // Only an unconditional traversal needs the full character count.
        // An early stop must not inspect the suffix to size its history.
        if (text && !fixedLength) return default;
        // A suspended row can own a whole inner traversal. Estimate the
        // direct work from literal bounds, without demanding any captures.
        // This only sizes a window. It never authorizes charging a visit.
        int width = fixedLength ? FullWidth : StepWidth;
        long perRow = 1;
        bool variableWork = false;
        foreach (var step in body.Steps)
        {
            var inner = step.Activity;
            if (Iteration.StepName(inner.Name) is not { } target) continue;
            width = Math.Min(width, StepWidth);
            if (LiteralVisits(body, inner) is long visits) perRow += Math.Min(FullWidth, visits);
            else variableWork = true;
            // Even a fixed number of batches can hide another traversal.
            // Measure that work on demand instead of expanding the plan.
            if (!variableWork && definitions.TryGetValue(target, out var nested) && Iteration.Uses(nested))
                variableWork = true;
        }
        width = Math.Min(width, (int)Math.Max(1, FullWidth / perRow));
        return new(tuple.Inputs, fixedLength ? 0 : root, width, variableWork,
            fixedLength ? new(() => FirstInput.Analyze(body, tuple.Inputs, definitions, width)) : null);

        Activity? Plain(int slot) => IsPlain(body.Steps[slot - 1]) ? body.Steps[slot - 1].Activity : null;
    }

    internal static bool IsPlain(Step step) => step is
        { Previous: null, Predecessors.IsDefaultOrEmpty: true,
          Activity: { Effect: Effect.Pure, Guards.IsEmpty: true, After.IsEmpty: true } };

    internal static long? LiteralVisits(Plan owner, Activity call)
    {
        if (Literal(call.Inputs[0]) is not int start) return null;
        if (!Iteration.IsRange(call.Name)) return Math.Max(0, start);
        return Literal(call.Inputs[2]) is int end ? Math.Max(0, (long)end - start) : null;

        int? Literal(int id) => owner.Steps[id - 1] is
            { Activity: { Form: Form.Constant, Type: "int", Literal: int n } } step && IsPlain(step) ? n : null;
    }

    // Only full windows with an earlier boundary use this shortcut.
    // A store may rotate fields or share one result between several.
    internal FirstInput? Leading(int slot)
    {
        if (First == null) return null;
        return First.Value[Fields.IndexOf(slot)];
    }

    internal const int FullWidth = 1024;
    internal const int StepWidth = 256;
    internal const int MinimumVisits = RecentVisits.Limit;
    internal int FirstWidth => VariableWork ? 1 : Width;

    internal static bool Candidate(object? source, int? end) => source switch
    {
        int n => (end == null ? n : (long)end.Value - n) >= MinimumVisits,
        string text => text.Length >= MinimumVisits,
        TextPieces parts => parts.Length >= MinimumVisits,
        _ => false
    };

    internal readonly record struct Bounds(int First, int Last, object Seed, TextIndex? Characters = null);

    internal bool Begin(object source, int? end, object seed, IterationSession session, BlockUse reads, out Bounds bounds)
    {
        bounds = default;
        if (Fields.IsDefault) return false;
        int first = 0, last;
        int minimum = FirstWidth * RecentVisits.Limit;
        TextIndex? characters = null;
        if (source is int origin)
        {
            if (end.HasValue) first = origin;
            last = end ?? origin;
        }
        else
        {
            // Check for observation and metering before indexing any text.
            if (Root != 0 || !session.TryAdmitDeferred(0)) return false;
            string text = source is TextPieces parts ? session.Resolve(parts) : (string)source;
            if (text.Length < minimum) return false;
            characters = session.Text(text);
            last = session.TextVisits(characters);
        }

        // A signed range can span more than Int32.MaxValue visits.
        // Charge the full traversal before shortening the stored prefix.
        long count = (long)last - first;
        if (count < minimum || !session.TryAdmitDeferred(Root == 0 ? count : 0)) return false;
        // The counter summary uses the ordinal, while the final step still
        // sees its original position. Keep a possibly failing update lazy.
        if (Root == 0 && reads.Release(0, static (_, _) => false, count - 1, true, out var prior))
        {
            first = last - 1;
            seed = prior ?? seed;
        }
        bounds = new(first, last, seed, characters);
        return true;
    }
}

internal partial class IterationSession
{
    private RecentVisits? windows;
    internal RecentVisits Windows => windows ??= new();
    internal bool HasVisitLimit => remaining.HasValue;
    internal int TextVisits(TextIndex index) => index.CountForAdmission(Token, remaining ?? long.MaxValue);
}

// A single call can retain many completed loops while a consumer
// decides which fields to read. Share the allowance across that call.
// Weak references keep the cache from extending any result's lifetime.
internal sealed class RecentVisits
{
    internal interface IBoundary { void Discard(); }
    internal const int Limit = 4;
    private readonly WeakReference<IBoundary>?[] recent = new WeakReference<IBoundary>?[Limit];

    // Lifetime checks must not keep the measured graph alive or enable
    // iteration tracing, which deliberately visits every row directly.
    internal Action<WeakReference>? Opened { get; set; }

    internal void Touch(IBoundary current)
    {
        int i = 0;
        while (i < recent.Length &&
            !(recent[i]?.TryGetTarget(out var item) == true && ReferenceEquals(item, current))) i++;
        if (i == 0) return;
        if (i == recent.Length)
        {
            i--;
            if (recent[i]?.TryGetTarget(out var old) == true) old.Discard();
            (recent[i] ??= new(current)).SetTarget(current);
        }
        var first = recent[i];
        for (; i > 0; i--) recent[i] = recent[i - 1];
        recent[0] = first;
    }
}

// With either limit, rebuilding transient cells follows the original
// stream of pure field demands. Charge only its new suffix. Captures
// and previous windows always run on their original owner.
internal sealed class WindowAccount(IterationSession session, EntryRunner.Calls? calls, TextIndex? characters = null)
    : IReplayVisits
{
    private long paidVisits, paidCalls, visits, dispatches;

    internal object Item(int index) => characters == null ? (object)index :
        new System.Text.Rune(characters.At(index, session.Token));
    public TextIndexes Texts => session.Texts;
    internal CancellationToken Token => session.Token;
    internal EntryRunner.Calls? Calls => calls == null ? null : new ReplayCalls(this);
    // A new unmetered field may take a different path through the same
    // rows. Its physical visit count is only a sample for sizing.
    internal void Restart(bool replayPrefix)
    {
        visits = dispatches = 0;
        if (!replayPrefix) paidVisits = 0;
    }
    internal long VerifiedVisits()
    {
        if (visits != paidVisits || dispatches != paidCalls)
            throw new InvalidOperationException("Inconsistent work while reconstructing loop state.");
        return paidVisits;
    }

    public void Visit()
    {
        if (++visits <= paidVisits) return;
        session.Admit();
        paidVisits++;
    }

    // The first dependency is behind either calls or nested visits. On
    // resuming, the regular evaluator consumes the same paid prefix.
    internal bool Begin(FirstInput input)
    {
        Token.ThrowIfCancellationRequested();
        if (input.Visits != 0)
        {
            if (!session.TryAdmitDeferred(input.Visits)) return false;
            paidVisits = input.Visits;
        }
        if (calls == null) return true;
        for (int i = 0; i < input.Calls; i++)
        {
            if ((i & 63) == 63) Token.ThrowIfCancellationRequested();
            Call();
        }
        return true;
    }

    private void Call()
    {
        if (++dispatches <= paidCalls) return;
        calls!.Admit();
        paidCalls++;
    }

    private sealed class ReplayCalls(WindowAccount owner) : EntryRunner.Calls(0)
    {
        internal override void Admit() => owner.Call();
    }
}

// A late lookup can need all the keys of an earlier loop and leave its
// values entirely unused. Keep each requested scalar at window boundaries.
// Keep the private graph of suspended computations only for nearby windows.
// The checked, prepared and emitted paths each use their own normal evaluator.
internal abstract class LoopHistory<T>(int start, object seed, IterationSession session, EntryRunner.Calls? calls,
    LoopCheckpoints proof, TextIndex? characters = null)
{
    protected readonly LoopCheckpoints Proof = proof;

    // A saved row only exposes the final block fields. Assign one small
    // slot per distinct producer, preserving aliases and field order. A
    // reconstruction still requests the original activity, never its slot.
    protected readonly FieldLayout Layout = new(proof.Fields);

    protected readonly struct FieldLayout
    {
        internal readonly ImmutableArray<int> Activities;
        internal readonly ImmutableArray<int> Slots;

        internal FieldLayout(ImmutableArray<int> fields)
        {
            var activities = ImmutableArray.CreateBuilder<int>(fields.Length);
            var slots = ImmutableArray.CreateBuilder<int>(fields.Length);
            foreach (int id in fields)
            {
                int index = activities.IndexOf(id);
                if (index < 0)
                {
                    index = activities.Count;
                    activities.Add(id);
                }
                slots.Add(index + 1);
            }
            Activities = activities.DrainToImmutable();
            Slots = slots.MoveToImmutable();
        }

        internal T[] Project(T[] values)
        {
            if (values.Length == Slots.Length) return values;
            var result = new T[Slots.Length];
            for (int i = 0; i < result.Length; i++) result[i] = values[Slots[i] - 1];
            return result;
        }
    }

    protected abstract T Field(object state, int index);
    private FirstInput? Leading(int slot, int first, int last) =>
        first > start && last - first == Proof.Width ? Proof.Leading(slot) : null;
    protected abstract object Wrap(Boundary boundary);
    protected abstract Window Open(int first, int last, object prior, WindowAccount account);

    // A nested bound may be expensive or fail. Start with one
    // row and use only work already admitted by this invocation. Grow
    // gradually when a projection has yet to reach the inner traversal.
    // Never repartition a window that already owns requests or charges.
    private int nextWidth = proof.FirstWidth;
    private bool measuredInnerWork;
    // Four retained windows can cover up to 64 outer rows before
    // an inner traversal tells us how much work each row carries.
    private const int UnmeasuredWidth = 16;

    private void AdjustWidth(int rows, long visits, bool field)
    {
        if (!Proof.VariableWork) return;
        // A stop test alone gives no estimate for a delayed field.
        // Once a field is read, group short runs even if all nested
        // traversals seen so far were empty. Bound this initial growth
        // because another field can still reach a much larger loop.
        if (visits <= (Proof.Root == 0 ? 0 : rows))
        {
            if (field && !measuredInnerWork)
            {
                int limit = Math.Min(Proof.Width, UnmeasuredWidth);
                nextWidth = Math.Max(nextWidth, Math.Min(limit, 2 * rows));
            }
            return;
        }
        measuredInnerWork = true;
        int perRow = (int)Math.Min(LoopCheckpoints.FullWidth, visits / rows);
        if (Proof.Root == 0) perRow++;
        int width = LoopCheckpoints.FullWidth / Math.Max(1, perRow);
        nextWidth = Math.Clamp(width, 1, Math.Min(Proof.Width, 2 * rows));
    }

    // Constant-false stops build the last window first. Earlier windows
    // need to exist only if some operation asks for their outputs.
    internal object End(int end) => Wrap(new Boundary(this,
        (int)Math.Max(start, (long)end - nextWidth), end, null));

    // With a real stop test, advance from the start. Use the regular
    // work stack for external dependencies and only expose the fields
    // of the last visited row. No demand for a field is invented here.
    internal Walk Start(int end) => new(this, start, end, seed);

    internal sealed class Walk(LoopHistory<T> history, int first, int end, object seed)
    {
        private Boundary? part;
        private int position = first, last;
        internal object? Result { get; private set; } = seed;

        internal bool Advance(out T cell)
        {
            while (true)
            {
                if (part == null)
                {
                    last = (int)Math.Min(end, (long)position + history.nextWidth);
                    part = new(history, position, last, Result);
                }
                if (!part.Read(0, out cell)) return false;
                Result = part.Failed ? null : history.Wrap(part);
                if (Result == null || part.Stopped || last == end) return true;
                position = last;
                part = null;
            }
        }
    }

    // Slot zero means the ordered visit and its stop decision. Every
    // positive slot is an actual field of the returned block state.
    protected abstract class Window(int first, int last, object prior, WindowAccount account, int root)
    {
        private int position = first;
        internal int End => position;
        private object state = prior;
        private bool active;
        internal bool Failed { get; private set; }
        internal bool Stopped { get; private set; }
        protected object Item(int index) => account.Item(index);
        protected abstract void StartVisit(int index, object input);
        protected abstract object DeferredState();
        protected abstract bool Resolve(int id, out T cell);
        protected abstract IterationResult? Result(T cell);
        internal abstract void Close();

        internal bool Read(int id, out T cell)
        {
            if (id != 0)
            {
                // New frames either have a constant stop or cover rows
                // already visited up to a known end.
                while (position < last && !Stopped)
                {
                    if ((position & 63) == 0) account.Token.ThrowIfCancellationRequested();
                    StartVisit(position++, state);
                    state = DeferredState();
                }
                return Resolve(id, out cell);
            }

            do
            {
                if (!active)
                {
                    account.Token.ThrowIfCancellationRequested();
                    account.Visit();
                    StartVisit(position++, state);
                    active = true;
                }
                if (!Resolve(root, out cell)) return false;
                active = false;
                if (Result(cell) is not { } step) { Failed = true; return true; }
                state = step.State;
                if (step.Stop) { Stopped = true; return true; }
            } while (position < last);
            return true;
        }
    }

    private bool PreserveRequests => session.HasVisitLimit || calls != null;
    private WindowAccount Account() => new(session, calls, characters);
    private void Touch(Boundary boundary) => session.Windows.Touch(boundary);
    private void Track(Window window) => session.Windows.Opened?.Invoke(new(window));
    private object Previous(int first) => first == start ? seed : End(first);

    internal sealed class Boundary(LoopHistory<T> history, int first, int end, object? previous)
        : RecentVisits.IBoundary
    {
        private readonly WindowAccount account = history.Account();
        private readonly List<int>? requests = history.PreserveRequests ? [] : null;
        private Window? open;
        private int resolved;
        internal bool Failed => open!.Failed;
        internal bool Stopped => open!.Stopped;

        void RecentVisits.IBoundary.Discard()
        {
            open?.Close();
            open = null;
            resolved = 0;
        }

        // Only pending cells arrive here. The outer execution owns completed
        // values. With a quota we replay the original requests in order to
        // preserve their paid prefix. Otherwise ask only for the new field.
        internal bool Read(int id, out T cell)
        {
            // A new predecessor is wholly pending. When the first edge
            // is known, ask for it without building a window of suspended
            // visits, then resume normally on the same stack.
            if (previous == null && id > 0 &&
                history.Leading(id, first, end) is { } input && account.Begin(input))
            {
                requests?.Add(id);
                previous = history.Previous(first);
                cell = history.Field(previous, input.Field);
                return false;
            }
            history.Touch(this);
            if (requests != null && (requests.Count == 0 || requests[^1] != id)) requests.Add(id);
            if (open == null)
            {
                previous ??= history.Previous(first);
                account.Restart(requests != null);
                open = history.Open(first, end, previous, account);
                history.Track(open);
            }
            while (requests == null || resolved < requests.Count)
            {
                int requested = requests?[resolved] ?? id;
                bool finished = open.Read(requested, out cell);
                if (finished && requests != null && ++resolved < requests.Count) continue;
                // Without the stop request in the log, the original cut
                // must be known before rebuilding a field after a break.
                if (requests == null && requested == 0 && open.Stopped) end = open.End;
                history.AdjustWidth(end - first, account.VerifiedVisits(), requested != 0);
                return finished;
            }
            throw new InvalidOperationException("A completed checkpoint must use its settled cell.");
        }
    }
}
