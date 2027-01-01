// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation.Frozen;

namespace Monad.MapExecution;

/// <summary>Optional host controls. Each top-level invocation has a fresh quota,
/// shared by all its ordinary loops. Historical folds keep their own contract.</summary>
public sealed record IterationOptions
{
    public long? MaxIterations { get; }
    public Action<IterationEvent>? Observe { get; }

    public IterationOptions(long? maxIterations = null, Action<IterationEvent>? observe = null)
    {
        if (maxIterations < 0) throw new ArgumentOutOfRangeException(nameof(maxIterations));
        MaxIterations = maxIterations;
        Observe = observe;
    }
}

public enum IterationPhase { Open, Visit, Close }
/// <summary>ExactCount is -1 for text, which can stop before reading the suffix.
/// The original 32-bit properties return -1 when an exact value does not fit.</summary>
public readonly record struct IterationEvent(string Step, IterationPhase Phase, int Visits, int Count)
{
    public long ExactVisits { get; internal init; } = Visits;
    public long ExactCount { get; internal init; } = Count;
    public bool HasKnownCount => ExactCount >= 0;
}

/// <summary>A host stop, outside the set of recoverable Give value failures.</summary>
public sealed class IterationLimitException(long limit)
    : InvalidOperationException($"The host iteration quota of {limit} visits is exhausted.")
{
    public long Limit { get; } = limit;
}

internal sealed record IterationResult(bool Stop, object State);

// The scalar runner also builds independently of the retained entry runner.
// Keep its visit accounting independent of the retained frame cache.
internal interface IReplayVisits
{
    TextIndexes Texts { get; }
    void Visit();
}

internal partial class IterationSession(CancellationToken token, IterationOptions? options)
{
    internal IReplayVisits? Replay { get; init; }
    internal LoopMeasurement? Loops { get; init; }
    public CheckedWorkMeter? Meter { get; init; }
    internal bool IsRecording { get => field || options?.Observe != null; init; }

    // Immutable literal storage is shared by calls to one plan. Admission
    // is local to this execution, independent of CLR cache temperature.
    private HashSet<Monad.Computation.Activity>? used;
    public bool FirstUse(Monad.Computation.Activity activity) =>
        (used ??= new(ReferenceEqualityComparer.Instance)).Add(activity);
    private long? remaining = options?.MaxIterations;

    // A reconstructed window has its own visit accounting, but still
    // runs on the same demand stack and reads the same immutable text.
    private TextIndexes? texts;
    internal TextIndexes Texts => texts ??= Replay?.Texts ?? new();
    internal TextConstruction? Construction { get; init; }
    internal ByteConstruction? ByteWork { get; init; }
    internal string Resolve(TextPieces value) => Texts.Resolve(value, Token, Construction);
    internal TextIndex Text(string value) => Texts.Get(value);

    public CancellationToken Token => token;
    public void Check() => token.ThrowIfCancellationRequested();

    // Column scans and outputs are admitted by the codec before each unit of work.
    private Action<long>? columnCharge;
    public Action<long>? ColumnCharge => Meter == null && !token.CanBeCanceled ? null :
        columnCharge ??= bytes =>
        {
            Check();
            Meter?.ChargeData(bytes);
        };

    // A counted loop with an unconditional lazy tuple result has no
    // observable operations in its body until a field is requested.
    // A trace, observer, different scheduler or work meter still visits
    // every step normally. Never combine those with a reconstructed frame.
    internal bool TryAdmitDeferred(long visits)
    {
        if (Replay != null || IsRecording || Loops != null ||
            Meter != null || Construction != null || ByteWork != null) return false;
        Check();
        if (remaining is long left)
        {
            if (visits > left)
            {
                remaining = 0;
                throw new IterationLimitException(options!.MaxIterations!.Value);
            }
            remaining = left - visits;
        }
        return true;
    }

    public void Admit()
    {
        Check();
        if (Replay != null) { Replay.Visit(); return; }
        Meter?.Charge(new(0, 1, 0));
        if (remaining is not { } count) return;
        if (count == 0) throw new IterationLimitException(options!.MaxIterations!.Value);
        remaining = count - 1;
    }

    // A host observer can throw an exception with the same CLR type as a
    // checked operation. Such a failure is outside the program's data.
    private Exception? observerFault;
    public bool IsObserverFault(Exception error) => ReferenceEquals(error, observerFault);

    public void Notify(string step, IterationPhase phase, long visits, long count)
    {
        if (options?.Observe is not { } observer) return;
        try
        {
            observer(new(step, phase, visits > int.MaxValue ? -1 : (int)visits, count > int.MaxValue ? -1 : (int)count)
                { ExactVisits = visits, ExactCount = count });
        }
        catch (Exception error) { observerFault = error; throw; }
    }
}

/// <summary>Check for exhaustion without pulling an element. Check cancellation and
/// charge before access. Disposing a partially consumed cursor never advances it.</summary>
internal sealed partial class IterationCursor : IDisposable
{
    private readonly IterationSession session;
    private readonly string step;
    private readonly ReadOnlyMemory<byte>? bytes;
    private readonly BytePieces? packet;
    private ReadOnlyMemory<byte> page;
    private readonly FrozenBytes? table;
    private readonly string? text;
    private int offset;
    private readonly int first;
    private readonly long count;
    private long visits;
    private bool closed;

    public IterationCursor(IterationSession session, string step, object source, int? end = null)
    {
        this.session = session;
        this.step = step;
        session.Check();
        if (source is TextPieces pieces) source = session.Resolve(pieces);
        if (end is { } exclusive)
        {
            first = (int)source;
            // Two valid int endpoints can be 4,294,967,295 visits apart.
            count = Math.Max(0, (long)exclusive - first);
        }
        else if (source is int bound) count = Math.Max(0, bound);
        else if (source is BytePieces joined)
        {
            packet = joined;
            count = joined.Length;
        }
        else if (source is BytePieces.Window window)
        {
            packet = window.Owner;
            offset = window.Start;
            count = window.Length;
        }
        else if (source is FrozenBytes frozen)
        {
            table = frozen;
            count = frozen.Count;
        }
        else if (source is string input)
        {
            text = input;
            count = -1;
        }
        else
        {
            bytes = ScalarRunner.View(source);
            count = bytes.Value.Length;
        }
        session.Notify(step, IterationPhase.Open, 0, count);
    }

    // Trace indices are zero-based visit ordinals, independent of the
    // counter value. All bounded history formats fill before Int32.MaxValue.
    internal long Ordinal => visits - 1;
    public int Index => visits - 1 > int.MaxValue ? -1 : (int)(visits - 1);

    public bool MoveNext(out object item)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        session.Check();
        if (text == null ? visits == count : offset == text.Length) { item = null!; return false; }
        session.Admit();
        if (text != null)
        {
            var scalar = System.Text.Rune.GetRuneAt(text, offset);
            offset += scalar.Utf16SequenceLength;
            item = scalar;
        }
        else if (packet != null)
        {
            if (page.IsEmpty) page = packet.Segment(offset + (int)visits);
            item = (int)page.Span[0];
            page = page[1..];
        }
        else if (table is { } frozen) item = (int)frozen[(int)visits];
        else item = bytes is { } data ? data.Span[(int)visits] : checked((int)(first + visits));
        session.Notify(step, IterationPhase.Visit, ++visits, count);
        session.Check();
        return true;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        session.Notify(step, IterationPhase.Close, visits, count);
    }
}
