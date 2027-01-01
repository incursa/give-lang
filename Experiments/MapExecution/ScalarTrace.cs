// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace Monad.MapExecution;

public sealed record ScalarEvent(string Function, int Iteration, int Slot, string Operation,
    string Phase, string Value, bool Proven)
{
    public ImmutableArray<string>? Fields { get; init; }
    public string? HandledBy { get; init; }
    public string? Caught { get; init; }
}
public sealed record ScalarReplay(ImmutableArray<ScalarEvent> Events, bool Truncated, ScalarFailure? Failure);

/// <summary>IDs are one-based indices into Activations. Slot belongs to Parent.
/// The root has no parent, caller slot or iteration.</summary>
public sealed record ScalarActivation(string Method, int? Parent, int? Slot, int? Iteration);
public sealed record ScalarActivationReplay(ScalarReplay Replay, ImmutableArray<ScalarActivation> Activations,
    ImmutableArray<int> EventActivations, bool ActivationTruncated);

public static partial class ScalarRunner
{
    // Observe the same demand engine as Run. No references to caller data,
    // retained views or live execution frames are kept by the replay.
    public static ScalarReplay Trace(ScalarPlan program, object? input = null) =>
        Observe(program, input, false);

    /// <summary>Record the same demand path with all dynamic checks enabled.
    /// A truncated trace cannot authenticate a missing event.</summary>
    public static ScalarReplay TraceChecked(ScalarPlan program, object? input = null) =>
        Observe(program, input, true);

    /// <summary>Capture an invocation tree and event owners during one run.
    /// Cancellation and observer exceptions propagate without publishing a partial replay.</summary>
    public static ScalarActivationReplay TraceWithActivations(ScalarPlan program, object? input = null,
        CancellationToken token = default, IterationOptions? iterations = null)
    {
        token.ThrowIfCancellationRequested();
        var log = new ActivationLog();
        var session = new IterationSession(token, iterations) { IsRecording = true };
        var replay = Observe(program, input, false, log, session);
        session.Check();
        return new(replay, [.. log.Rows], [.. log.Owners], log.Truncated);
    }

    internal static void ValidateDebugBody(ScalarPlan program)
    {
        if (program is not { Input: "int", Output: "int", Functions.IsEmpty: true,
                UsesBlocks: false, UsesIteration: false } || program.Body.Steps.Length > TraceLimit)
            throw new ArgumentException("Select a single pure int main(int) body.");
    }

    // One checked invocation for the private editor host. The operation has
    // completed, but Get has not yet returned to its caller. This is a single
    // frame, so a slot can settle at most once. Do not infer the result from
    // the last event or publish a provisional fault as the request outcome.
    internal static ScalarResult<int> DebugChecked(ScalarPlan program, int input,
        Action<ScalarEvent, int?> settled)
    {
        ArgumentNullException.ThrowIfNull(settled);
        ValidateDebugBody(program);
        var argument = Argument(program, input);
        var origins = new Dictionary<Exception, int>(ReferenceEqualityComparer.Instance);
        var observer = new Observer(new Recording(null, null, (row, fault) =>
        {
            // The same exception can cross several frames of Get, including
            // rethrows of a cached failure after an earlier Recover.
            if (fault != null) origins.TryAdd(fault, row.Slot);
            settled(row, fault == null ? null : origins[fault]);
        }));
        try
        {
            int result = (int)Execute(program, program.Body, argument, 0, null, observer);
            return new ScalarResult<int>.Success(result);
        }
        catch (ObserverStopped error)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
            throw;
        }
        catch (Exception error) when (Classify(error) is { } kind)
        {
            return new ScalarResult<int>.Failure(kind);
        }
    }

    // Even a host OverflowException or InvalidDataException must cross every
    // Give failure filter (including Recover) before being unwrapped.
    private sealed class ObserverStopped(Exception cause) : Exception("Debugger stopped.", cause);

    private static ScalarReplay Observe(ScalarPlan program, object? input, bool checkAll,
        ActivationLog? log = null, IterationSession? session = null)
        => ObserveInput(program, Argument(program, input), checkAll, log, session, null);

    internal static ScalarReplay TraceBound(ScalarBinding binding, object[] cells) =>
        ObserveInput(binding.Program, cells, true, null, null, binding);

    private static ScalarReplay ObserveInput(ScalarPlan program, object? arg, bool checkAll,
        ActivationLog? log, IterationSession? session, ScalarBinding? binding)
    {
        var recording = new Recording(log, session);
        var observer = new Observer(recording);
        ScalarFailure? failure = null;
        try { Execute(program, program.Body, arg, 0, checkAll ? null : program.Proof, observer, session: session, binding: binding); }
        catch (Exception e) when (session?.IsObserverFault(e) != true && Classify(e) is { } kind) { failure = kind; }
        return recording.Finish(failure);
    }

    private const int TraceLimit = 4096;

    private sealed class ActivationLog
    {
        public readonly List<ScalarActivation> Rows = [new("main", null, null, null)];
        public readonly List<int> Owners = [];
        public bool Truncated;

        // A projected field may demand an older invocation long after its
        // cursor advanced. Track producers without rooting finished frames.
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlockExecution.Invocation, Observer> Frames = new();
    }

    private sealed class Observer(Recording recording, int owner = 1)
    {
        public Observer Child(string method, int slot, int iteration)
        {
            if (recording.Log is not { } log) return this;
            recording.Check();
            if (log.Rows.Count == TraceLimit)
            {
                log.Truncated = true;
                return this; // Recording now omits the entire remaining event suffix.
            }
            log.Rows.Add(new(method, owner, slot, iteration));
            return new(recording, log.Rows.Count);
        }

        public Observer For(BlockExecution.Invocation frame) =>
            recording.Log is { } log && log.Frames.TryGetValue(frame, out var found) ? found : this;

        public void Bind(BlockExecution.Invocation visit)
        {
            if (recording.Log is not { Truncated: false } log) return;
            var child = For(visit.Caller!).Child(visit.Name, visit.Call!.Id, visit.Visit);
            if (!log.Truncated) log.Frames.Add(visit, child);
        }

        public void Handled(string function, int iteration, Activity handler, ScalarFailure failure) =>
            recording.Handled(owner, function, iteration, handler, failure);

        public void Record(string function, int iteration, Activity a, string phase, object? value, bool proven,
            Exception? fault = null) =>
            recording.Record(owner, function, iteration, a, phase, value, proven, fault);
    }

    private sealed class Recording(ActivationLog? log, IterationSession? session,
        Action<ScalarEvent, Exception?>? live = null)
    {
        public ActivationLog? Log => log;
        public void Check() => session?.Check();
        private readonly ImmutableArray<ScalarEvent>.Builder events = ImmutableArray.CreateBuilder<ScalarEvent>();
        private bool truncated;
        private readonly Stack<(int Owner, string Function, int Iteration, int Slot, string Failure)> catches = new();

        // A handler may itself fail while computing its fallback. Attach that
        // first failure to the eventual handler event, independently of its
        // outcome. Cached failures produce no new events at the throw site.
        public void Handled(int owner, string function, int iteration, Activity handler, ScalarFailure failure)
        {
            if (truncated) return;
            catches.Push((owner, function, iteration, handler.Id, failure.ToString()));
            string by = handler.Name is "Recover" or "RecoverRecord" ? "Recover" : "Attempt";
            // A synchronous Get unwinds through a contiguous tail of faults.
            // Stop at an earlier catch, including a rethrow of a cached fault.
            for (int i = events.Count - 1; i >= 0 && events[i] is { Phase: "fault", HandledBy: null }; i--)
                events[i] = events[i] with { HandledBy = by };
        }

        // Internal tuples are positional. Never retain byte buffers, views or
        // aggregate contents.
        private static ImmutableArray<string> Snapshot(object[] fields) =>
            [.. fields.Take(8).Select(field => field switch
            {
                bool b => b ? "bool true" : "bool false",
                int n => "int " + n.ToString(CultureInfo.InvariantCulture),
                long n => "long " + n.ToString(CultureInfo.InvariantCulture),
                System.Text.Rune rune => $"char U+{rune.Value:X4}",
                _ when Integral.ExtendedType(field) is { } type => type + " " + Integral.Format(field),
                OwnedColumn.Snapshot column => $"{column.Length} bytes",
                BytePieces packet => $"{packet.Length} bytes",
                byte[] data => $"{data.Length} bytes",
                string text => $"{text.Length} UTF-16 units",
                string[] lines => $"{lines.Length} lines",
                _ => "unavailable"
            })];

        // Only inspect a value already demanded by Execute. Keep the existing
        // 120-unit wire limit and never encode the entire backing buffer.
        private static string BytePreview(byte[] bytes)
        {
            if (bytes.Length == 0) return "0 bytes";
            var prefix = bytes.AsSpan(0, Math.Min(bytes.Length, 16));
            return $"{bytes.Length} bytes · hex {Convert.ToHexString(prefix)}{(prefix.Length < bytes.Length ? "…" : "")}";
        }

        private static string TextPreview(string text, bool constant)
        {
            // A Select or Copy can forward the identical text. Never echo
            // controls or a hidden suffix through the forwarding event.
            if (!constant && text.Length > 120) return $"{text.Length} UTF-16 units";
            if (!constant && text.Length == 0) return text;
            if (text.Length is > 0 and <= 120 && text.EnumerateRunes().All(r =>
                Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)))
                return text;
            // JSON escaping costs up to six characters per UTF-16 unit.
            int count = Math.Min(15, text.Length);
            if (count > 0 && char.IsHighSurrogate(text[count - 1])) count--;
            var prefix = JsonEncodedText.Encode(text.AsSpan(0, count));
            return $"{text.Length} UTF-16 units · \"{prefix}\"{(count < text.Length ? "…" : "")}";
        }

        private static string RecordPreview(PublishedRecord record)
        {
            // Record names are ASCII identifiers of up to 200 characters.
            string label = $"{record.Type} ({record.Fields.Count} fields)";
            return label.Length <= 120 ? label : label[..80] + "…" + label[^39..];
        }

        public ScalarReplay Finish(ScalarFailure? failure) => new(events.ToImmutable(), truncated, failure);

        public void Record(int owner, string function, int iteration, Activity a, string phase, object? value, bool proven,
            Exception? fault)
        {
            Check();
            if (events.Count == TraceLimit || log?.Truncated == true) { truncated = true; return; }
            log?.Owners.Add(owner);
            bool constant = phase == "value" && a.Form == Form.Constant;
            var display = value switch
            {
                bool flag => flag ? "true" : "false",
                System.Text.Rune rune => $"U+{rune.Value:X4}",
                _ when value != null && Integral.ExtendedType(value) != null => Integral.Format(value),
                PublishedRecord r => RecordPreview(r),
                PublishedResult r => r.Ok ? "success" : $"error {r.Error}",
                PublishedOption o => o.HasValue ? "present" : "absent",
                byte[] data when constant => BytePreview(data),
                OwnedColumn.Snapshot column => $"{column.Length} bytes",
                byte[] data => $"{data.Length} bytes",
                BytePieces packet => $"{packet.Length} bytes",
                BytePieces.Window window => $"{window.Length} borrowed bytes",
                ReadOnlyMemory<byte> slice => $"{slice.Length} borrowed bytes",
                // The checked payload includes four length bytes per item.
                // Read only its size, without enumerating or retaining strings.
                string[] items when constant && a.Bytes is { } encoded => FormattableString.Invariant(
                    $"{items.Length} line{(items.Length == 1 ? "" : "s")} · {encoded.Length} encoded bytes"),
                string[] items => $"{items.Length} lines",
                IterationResult step => step.Stop ? "break" : "next",
                BlockExecution.State locals => $"{locals.Fields.Length} loop locals",
                object[] fields => $"{fields.Length} fields",
                string text => TextPreview(text, constant),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
            };
            string? caught = null;
            if (catches.TryPeek(out var top) && top.Owner == owner && top.Function == function && top.Iteration == iteration && top.Slot == a.Id)
                caught = catches.Pop().Failure;
            events.Add(new(function, iteration, a.Id, a.Name, phase, display, proven)
            {
                Fields = value is object[] tuple && value is not string[] ? Snapshot(tuple) : null,
                Caught = caught
            });
            if (live != null)
            {
                try { live(events[^1], fault); }
                catch (Exception error) { throw new ObserverStopped(error); }
            }
        }
    }
}
