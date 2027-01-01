// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Computation.Frozen;
using System.Text;
using System.Runtime.CompilerServices;
using Bcl = Monad.Runtime.Library;

namespace Monad.MapExecution;

public sealed record PublishedResult(int Error, object? Value)
{
    public bool Ok => Error == 0;
}

/// <summary>Fields follow source declaration order. Arrays are detached from caller storage.</summary>
public sealed record PublishedRecord(string Type, IReadOnlyDictionary<string, object> Fields);

public sealed record PublishedOption(bool HasValue, object? Value);

public enum ScalarFailure { Overflow, DivisionByZero, Bounds, Contract, InvalidValue }
public sealed class ContractException() : InvalidOperationException("Give requirement failed.");

public abstract record ScalarResult<T>
{
    public sealed record Success(T Value) : ScalarResult<T>;
    public sealed record Failure(ScalarFailure Kind) : ScalarResult<T>;
}

/// <summary>Only the selected value and its required predecessors are demanded.
/// Both modes run the same graph. RunChecked keeps every dynamic check.</summary>
public static partial class ScalarRunner
{
    // Keep a runtime-owned read-only copy per immutable literal, independent
    // of the number of requests or loop iterations. A weak key permits old
    // plans to leave the cache. No mutable host API can see this copy.
    private static readonly ConditionalWeakTable<ByteConstant, byte[]> literals = new();
    private static readonly ConditionalWeakTable<ByteConstant, string[]> sequences = new();
    internal static object Constant(Activity a) => a.Bytes is not { } octets ? Integral.Constant(a)
        : a.Name == "Lines" ? sequences.GetValue(octets, static value => LineConstants.Decode(value))
        : literals.GetValue(octets, static value => value.ToArray());

    private static object PublishValue(ScalarPlan program, object value, IterationSession? session = null) =>
        value is TextPieces text ? ResolveText(text, session) :
        value is BytePieces pieces ? pieces.ToArray(session?.Token ?? default, session?.ByteWork) :
        value is OwnedColumn.Snapshot column ? column.ToArray() :
        !program.HasByteConstants && !program.HasLineConstants ? value : value switch
        {
            byte[] data => data.Clone(),
            PublishedResult { Value: byte[] data } r => r with { Value = data.Clone() },
            PublishedOption { Value: byte[] data } o => o with { Value = data.Clone() },
            string[] lines => lines.Clone(),
            PublishedResult { Value: string[] lines } r => r with { Value = lines.Clone() },
            PublishedOption { Value: string[] lines } o => o with { Value = lines.Clone() },
            _ => value // PublishedRecord already snapshots every array leaf.
        };

    public static object Run(ScalarPlan program, object? input = null) =>
        Start(program, input, program.Proof);

    public static object RunChecked(ScalarPlan program, object? input = null) =>
        Start(program, input, null);

    public static object Run(ScalarPlan program, object? input, CancellationToken token, IterationOptions? iterations = null) =>
        Start(program, input, program.Proof, new(token, iterations));

    public static object RunChecked(ScalarPlan program, object? input, CancellationToken token, IterationOptions? iterations = null) =>
        Start(program, input, null, new(token, iterations));

    public static ScalarResult<T> TryRun<T>(ScalarPlan program, object? input = null)
    {
        var argument = Argument(program, input);
        if (typeof(T) != (program.Output switch
            {
                "bool" => typeof(bool), "int" => typeof(int), "long" => typeof(long), "bytes" => typeof(byte[]),
                "text" => typeof(string), "lines" => typeof(string[]),
                var t when Integral.Extended(t) => Integral.HostType(t),
                var t when t.StartsWith("record.", StringComparison.Ordinal) => typeof(PublishedRecord),
                var t when t.StartsWith("result.", StringComparison.Ordinal) => typeof(PublishedResult),
                var t when t.StartsWith("option.", StringComparison.Ordinal) => typeof(PublishedOption),
                _ => null
            })) throw new ArgumentException("Result type does not match the plan.");
        try { return new ScalarResult<T>.Success((T)PublishValue(program, Execute(program, program.Body, argument, 0, program.Proof))); }
        catch (Exception e) when (Classify(e) is { } kind) { return new ScalarResult<T>.Failure(kind); }
    }

    public static ScalarFailure? Classify(Exception e) => e switch
    {
        OverflowException => ScalarFailure.Overflow,
        DivideByZeroException => ScalarFailure.DivisionByZero,
        ArgumentOutOfRangeException => ScalarFailure.Bounds,
        ContractException => ScalarFailure.Contract,
        InvalidDataException => ScalarFailure.InvalidValue,
        _ => null
    };

    internal static object RunWithProof(ScalarPlan program, object? input, ScalarProof? proof, IterationSession? session = null) =>
        Start(program, input, proof, session);

    private static object Start(ScalarPlan program, object? input, ScalarProof? proof, IterationSession? session = null)
    {
        session?.Check();
        return PublishValue(program, Execute(program, program.Body, Argument(program, input), 0, proof, session: session), session);
    }

    private static object? Argument(ScalarPlan program, object? input) =>
        (program.Input, input) switch
        {
            (null, null) => null,
            (string type, PublishedRecord record) when type.StartsWith("record.", StringComparison.Ordinal) =>
                RecordArgument(program.InputLayout!, record),
            (string type, _) => OwnedArgument(type, input),
            _ => throw new InvalidDataException("Input does not match the declared parameter.")
        };

    internal static object OwnedArgument(string type, object? input) =>
        Snapshot(type, input) ?? throw new InvalidDataException("Input does not match the declared parameter.");

    // The prepared evaluator may cache boxed literals. Each crossing of
    // the host boundary owns its own value, including nested record leaves.
    internal static object? Snapshot(string type, object? input) =>
        (type, input) switch
        {
            ("bool", bool b) => b,
            ("int", int i) => (object)i,
            ("long", long l) => l,
            ("text", string s) => Bcl.Validate(s),
            ("text", TextPieces parts) => parts.Flatten(),
            ("bytes", OwnedColumn.Snapshot column) => column.ToArray(),
            ("bytes", BytePieces data) => data.ToArray(),
            ("bytes", byte[] b) => Bcl.Validate(b),
            ("lines", string[] lines) => Bcl.Validate(lines),
            _ when input != null && Integral.ExtendedType(input) == type =>
                Integral.FromNumber(type, Integral.Number(input)),
            _ => null
        };

    // Accept the public record shape only at entry. Never trust the caller's
    // key comparer, iteration order or mutable buffers. ScalarPlan has already
    // checked every descriptor label and the wire layout bounds.
    internal static object[] RecordArgument(RecordLayout layout, PublishedRecord record)
    {
        var values = new object[layout.Leaves.Length];
        Read(layout, record, 0);
        return values;

        void Read(RecordLayout shape, PublishedRecord input, int start)
        {
            if (input.Type != shape.Name || input.Fields == null || input.Fields.Count != shape.Fields.Length)
                throw new InvalidDataException("Record name or field count does not match the declared parameter.");
            var expected = shape.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
            foreach (var (key, value) in input.Fields)
            {
                if (key == null || !expected.Remove(key, out var field))
                    throw new InvalidDataException("Unexpected or repeated record field.");
                if (field.Child is { } child && value is PublishedRecord nested)
                    Read(child, nested, start + field.Offset);
                else values[start + field.Offset] = OwnedArgument(field.Type, value);
            }
            if (expected.Count != 0) throw new InvalidDataException("Missing record field.");
        }
    }

    // A step can ask for an outer slot on its first actual use. Reconstruct
    // the caller over the same memo cells, including cached faults. No step
    // keeps the caller alive after its invocation.
    private sealed class LoopScope(ScalarPlan program, object? input, ScalarProof? proof, Observer? observer,
        IterationSession session)
    {
        private readonly byte[] ready = new byte[program.Body.Steps.Length + 1];
        private readonly long[] numbers = new long[program.Body.Steps.Length + 1];
        private readonly object?[] objects = new object?[program.Body.Steps.Length + 1];
        public IterationSession Session => session;

        // Only on a fresh private frame after the pair proof. Bind zero
        // at a translated seed or a proven false exhaustion guard.
        public object DemandWithZero(int id, int slot)
        {
            numbers[slot] = 0;
            ready[slot] = 1;
            return Demand(id);
        }

        // Transfer one completed reduction after both lanes drain.
        // Keep the real producer state and every earlier memoized demand.
        public void Supply(int slot, int value)
        {
            session.Check();
            if (ready[slot] != 0) throw new InvalidOperationException("Slot already evaluated.");
            numbers[slot] = value;
            ready[slot] = 1;
        }

        public object Demand(int id)
        {
            // Count memo hits on direct numeric capture requests separately
            // from the first primitive settlement in each parent frame.
            if (ready[id] == 1 && session.Loops?.Parent is { } counts) counts.Hits[id]++;
            var frame = new Frame(program, program.Body, input, 0, proof, observer, "main", -1,
                ready, numbers, this, null, objects, session);
            return frame.Get(id)!;
        }
    }

    internal static object RunBound(ScalarBinding binding, object[] input) =>
        Execute(binding.Program, binding.Program.Body, input, 0, null, binding: binding);

    // At most 256 slots per invocation. No stack allocation in the loop.
    // Only numbers and readiness flags live on the stack. Managed references
    // (including cached failures) stay in GC-visible storage.
    private static object Execute(ScalarPlan program, Plan body, object? first, object second, ScalarProof? proof,
        Observer? observer = null, string function = "main", int iteration = -1,
        LoopScope? scope = null, Activity? call = null, IterationSession? session = null,
        ScalarBinding? binding = null, LoopValues? loop = null)
    {
        if (session == null && (program.UsesTextRanges || observer != null))
            session = new(default, null) { IsRecording = observer != null };
        if (body == program.Body && program.UsesBlocks)
            return new BlockExecution(program, proof, observer, session ?? new(default, null)).Run(first);
        if (body == program.Body && program.UsesIteration)
            return new LoopScope(program, first, proof, observer, session ?? new(default, null)).Demand(body.Result);
        int size = body.Steps.Length + 1;
        Span<byte> ready = stackalloc byte[size];
        ready.Clear();
        var frame = new Frame(program, body, first, second, proof, observer, function, iteration,
            ready, stackalloc long[size], scope, call, null, session, binding, loop);
        return frame.Get(body.Result)!;
    }

    private ref struct Frame(ScalarPlan? program, Plan body, object? first, object second, ScalarProof? proof,
        Observer? observer, string function, int iteration, Span<byte> flags, Span<long> storage,
        LoopScope? scope, Activity? call, object?[]? references, IterationSession? session,
        ScalarBinding? binding = null, LoopValues? loop = null)
    {
        private readonly Span<byte> ready = flags;
        private readonly Span<long> numbers = storage;
        private object?[]? objects = references;

        public object? Get(int id)
        {
            var a = body.Steps[id - 1].Activity;
            switch (ready[id])
            {
                case 1: return a.Type == "int" ? (object)(int)numbers[id] : numbers[id];
                case 2: return objects![id];
                case 3: throw (Exception)objects![id]!;
                case 4: return null;
            }
            try
            {
                foreach (int g in a.Guards)
                    if (((int)Get(Math.Abs(g))! != 0) != (g > 0))
                    {
                        observer?.Record(function, iteration, a, "skipped", null, false);
                        ready[id] = 4;
                        return null;
                    }
                foreach (int edge in a.After) Get(edge);
                object value = Evaluate(a);
                if (value is int or long)
                {
                    numbers[id] = Convert.ToInt64(value);
                    ready[id] = 1;
                }
                else
                {
                    (objects ??= new object?[ready.Length])[id] = value;
                    ready[id] = 2;
                }
                observer?.Record(function, iteration, a, "value", value, proof?.Proven(body, id) == true);
                return value;
            }
            catch (Exception e) when (Classify(e) != null)
            {
                (objects ??= new object?[ready.Length])[id] = e;
                observer?.Record(function, iteration, a, "fault", Classify(e), false, e);
                ready[id] = 3;
                throw;
            }
        }

        private PublishedRecord Publish(RecordLayout layout, System.Collections.Immutable.ImmutableArray<int> ids,
            ref int next)
        {
            var fields = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var member in layout.Fields)
            {
                object value = member.Child == null ? Get(ids[next++])! : Publish(member.Child, ids, ref next);
                fields.Add(member.Name, value switch
                {
                    OwnedColumn.Snapshot column => column.ToArray(),
                    TextPieces parts => ResolveText(parts, session),
                    BytePieces bytes => bytes.ToArray(session?.Token ?? default, session?.ByteWork),
                    Array data => data.Clone(),
                    _ => value
                });
            }
            return new(layout.Name, fields.AsReadOnly());
        }

        private object Evaluate(Activity a)
        {
            if (a.Form == Form.Argument)
                return a.Id switch { 1 => first!, 2 => second, _ => scope!.Demand(call!.Inputs[a.Id - 1]) };
            if (a.Form == Form.Constant) return Constant(a);
            var ids = a.Inputs;
            if (a.Name == "Pack")
            {
                var fields = new object[ids.Length];
                for (int i = 0; i < ids.Length; i++) fields[i] = Get(ids[i])!;
                return fields;
            }
            if (a.Name is "FailureCode" or "RecordError" or "ValueOrDefault")
            {
                try
                {
                    object result = Get(ids[0])!;
                    return a.Name == "ValueOrDefault" ? result : 0;
                }
                catch (Exception e) when (scope?.Session.IsObserverFault(e) != true && Classify(e) is { } kind)
                {
                    observer?.Handled(function, iteration, a, kind);
                    return a.Name == "ValueOrDefault" ? DefaultValue(a.Type) : ErrorCode(kind);
                }
            }
            if (a.Name is "Recover" or "RecoverRecord")
            {
                try { return Get(ids[0])!; }
                catch (Exception e) when (scope?.Session.IsObserverFault(e) != true && Classify(e) is { } kind)
                {
                    observer?.Handled(function, iteration, a, kind);
                    return Get(ids[1])!;
                }
            }
            if (a.Name is "PublishRecord" or "PublishRecordResult")
            {
                bool attempted = a.Name == "PublishRecordResult";
                int start = attempted ? 1 : 0;
                int code = attempted ? (int)Get(ids[0])! : 0;
                if (code is < 0 or > 5) throw new InvalidDataException("Invalid result error code.");
                if (code != 0) return new PublishedResult(code, null);
                int next = start;
                var record = Publish(program!.OutputLayout!, ids, ref next);
                return attempted ? new PublishedResult(0, record) : record;
            }
            object x = Get(ids[0])!;
            if (a.Name.StartsWith("Field.", StringComparison.Ordinal))
                return ((object[])x)[int.Parse(a.Name.AsSpan(6), System.Globalization.CultureInfo.InvariantCulture)];
            if (a.Name == "OptionalValue") return (int)x == 0 ? DefaultValue(a.Type) : Get(ids[1])!;
            if (a.Name == "PublishResult")
            {
                if ((int)x is < 0 or > 5) throw new InvalidDataException("Invalid result error code.");
                return new PublishedResult((int)x, (int)x == 0 ? Materialize(Get(ids[1]), session) : null);
            }
            if (a.Name == "PublishOption")
            {
                if ((int)x is not (0 or 1)) throw new InvalidDataException("Invalid option tag.");
                return new PublishedOption((int)x == 1, (int)x == 1 ? Materialize(Get(ids[1]), session) : null);
            }
            if (a.Form == Form.Select) return Get(ids[(int)x != 0 ? 1 : 2])!;
            bool proven = proof?.Proven(body, a.Id) == true;
            if (a.Name == "Require")
            {
                if (!proven && (int)x == 0) throw new ContractException();
                return Get(ids[1])!;
            }
            if (a.Name is "IterationResult" or "BlockResult") return new IterationResult((bool)x, Get(ids[1])!);
            if (Iteration.StepName(a.Name) is { } target)
            {
                int? end = Iteration.IsRange(a.Name) ? (int)Get(ids[2])! : null;
                object state = Get(ids[1])!;
                using var cursor = new IterationCursor(scope!.Session, target, x, end);
                var fn = program!.Functions[target];
                var values = LoopValues.Open(fn, a.Id, scope.Session);
                while (cursor.MoveNext(out object item))
                {
                    values?.Visit();
                    var next = (IterationResult)Execute(program, fn, state, item, proof,
                        observer?.Child(target, a.Id, cursor.Index), target, cursor.Index, scope, a, scope.Session, loop: values);
                    scope.Session.Check();
                    state = next.State;
                    if (next.Stop) break;
                }
                return state;
            }
            if (ScalarPlan.FoldName(a.Name) is { } step)
            {
                var bytes = Materialize(x) as byte[];
                int count = bytes?.Length ?? (int)x;
                if (count is < 0 or > ScalarPlan.MaxIterations)
                    throw new ArgumentOutOfRangeException(nameof(count), "Fold requires 0..65536 steps.");
                object state = Get(ids[1])!;
                var fn = program!.Functions[step];
                for (int i = 0; i < count; i++)
                    state = Execute(program, fn, state, bytes == null ? i : bytes[i], proof,
                        observer?.Child(step, a.Id, i), step, i, session: session);
                return state;
            }
            object? y = ids.Length >= 2 ? Get(ids[1]) : null;
            object? z = ids.Length == 3 ? Get(ids[2]) : null;
            // Guards, After edges and every strict operand have already
            // settled for this visit, including on a cross-visit hit.
            if (loop != null) return loop.Apply(a, x, y, z, session, proven, observer == null ? body : null);
            if (scope != null && call == null)
            {
                var parent = session?.Loops?.Parent;
                if (session is PairSession pair && pair.Parents?[a.Id] is { } cell)
                    return cell.Apply(a, x, y!, pair, parent);
                if (parent != null) parent.Executions[a.Id]++;
            }
            return binding == null ? Primitive(a, x, y, z, session, proven, observer == null ? body : null) :
                binding.Apply(a, x, y, z);
        }
    }

    // Called only after guards, ordering and all strict operands have settled.
    // The codec owns the complete scan and output debit, including on faults.
    internal static object Primitive(Activity a, object x, object? y, object? z,
        IterationSession? session, bool proven = false, Plan? owner = null)
    {
        if (a.Name == "Concat" && session is { Meter: null, IsRecording: false })
            return TextPieces.Join(x, y!, session.Construction);
        if (x is TextPieces pieces)
        {
            if (a.Name == "Copy") return pieces;
            if (a.Name == "Length") return pieces.Length;
            x = ResolveText(pieces, session);
        }
        // A read-only, invocation-owned range can stay in place when
        // every use of Retain is a local text conversion. The decoder
        // still runs only when the corresponding result is demanded.
        if (a.Name == "Retain" && x is ReadOnlyMemory<byte> view && owner != null &&
            session?.Meter == null && session?.IsRecording != true && ByteTextRange.OnlyConversions(owner, a.Id))
        {
            if (session?.ByteWork is { } work) work.BorrowedBytes += view.Length;
            return new ByteTextRange(view);
        }
        if (session is { Meter: null })
        {
            // Inspect the joined value before either operand is forced into
            // a contiguous array. A column used as raw bytes still observes
            // its canonical framing.
            if (a.Name == "ConcatBytes")
                return BytePieces.Join(x is OwnedColumn.Snapshot l ? l.ToArray() : x,
                    y is OwnedColumn.Snapshot r ? r.ToArray() : y!, session.ByteWork);
            if (a.Name == "ReplaceByte" && (x is BytePieces || x is byte[] { Length: > BytePieces.PageSize }))
                return BytePieces.Replace(x, (int)y!, (int)z!, session.ByteWork);
        }
        if (x is ByteTextRange range) return range.Convert(a.Name);
        if (x is BytePieces packet)
        {
            if (a.Name == "Copy") return packet;
            if (a.Name == "ByteCount") return packet.Length;
            if (a.Name == "ByteAt") return packet.At((int)y!);
            if (a.Name == "Slice") return packet.Slice((int)y!, (int)z!);
            x = packet.ToArray(session?.Token ?? default, session?.ByteWork);
        }
        else if (x is BytePieces.Window window)
        {
            if (a.Name == "Copy") return window;
            if (a.Name == "ByteCount") return window.Length;
            if (a.Name == "ByteAt") return window.At((int)y!);
            if (a.Name == "Slice") return window.Slice((int)y!, (int)z!);
            if (a.Name == "Retain") return window.Retain(session?.Token ?? default, session?.ByteWork);
            throw new InvalidDataException("Invalid borrowed byte operation.");
        }
        // A bytes cell may itself be an immutable typed column. Forward
        // the snapshot on column operations so indexing can recover it.
        if (x is byte[] or OwnedColumn.Snapshot && a.Form == Form.Apply && a.Effect == Effect.Pure &&
            ColumnOperation.TryParse(a.Name, out var op, out var port))
            return OwnedColumn.Apply(port, op, x,
                y is TextPieces or BytePieces ? Materialize(y, session) : y,
                z is TextPieces or BytePieces ? Materialize(z, session) : z, session?.ColumnCharge);

        y = Materialize(y, session);
        z = Materialize(z, session);
        if (x is OwnedColumn.Snapshot source)
        {
            if (a.Name == "ByteCount") return source.Length;
            if (a.Name is not ("Copy" or "ByteAt" or "Slice")) x = source.ToArray();
        }
        var meter = session?.Meter;
        if (a.Name == "Length" && x is TextWidth width) return width.Units;
        if (session != null && x is string text && a.Name is "CodePointAt" or "CodePointCount" or "CodePointRange")
        {
            var index = session.Text(text);
            // Reusing positions must not change the model's data budget.
            meter?.Inspect(a.Name, x, y, index.Utf8Bytes);
            object answer = a.Name switch
            {
                "CodePointAt" => index.At((int)y!, session.Token),
                "CodePointCount" => index.Count(session.Token),
                // Observers see the exact substring and meters debit its
                // UTF-8 payload. Both retain the ordinary producer.
                _ when owner != null && meter == null && !session.IsRecording && TextWidth.OnlyLength(owner, a.Id)
                    => index.Measure((int)y!, (int)z!, session.Token),
                _ => index.Slice((int)y!, (int)z!, session.Token)
            };
            meter?.Produced(answer);
            return answer;
        }
        if (meter != null && x is string input && a.Name == "Length")
            meter.Inspect(a.Name, x, y, session!.Text(input).Utf8Bytes);
        else meter?.Inspect(a.Name, x, y);
        var value = a.Inputs.Length == 3 ? ApplyTernary(a, x, y!, z!) :
            proven ? ProvenNumber(a, x, y) : Apply(a, x, y);
        if (a.Name != "Copy") meter?.Produced(value);
        return value;
    }

    private static object ApplyTernary(Activity a, object x, object y, object z)
    {
        // Use separate returns. A switch expression can implicitly convert
        // the owned byte[] result to ReadOnlyMemory<byte> before boxing.
        if (a.Name == "CodePointRange") return TextRanges.Slice((string)x, (int)y, (int)z);
        if (a.Name == "Slice" && x is FrozenBytes table) return table.Slice((int)y, (int)z);
        if (a.Name == "Slice") return View(x).Slice((int)y, (int)z);
        if (a.Name == "ReplaceByte") return ReplaceByte((byte[])x, (int)y, (int)z);
        if (a.Name is "WithBit" or "WithBitEnd") return Integral.WithBit(a.Type, x, y, (Bit)z, a.Name == "WithBitEnd");
        throw new InvalidDataException($"Unknown ternary operation '{a.Name}'.");
    }

    private static byte[] ReplaceByte(byte[] data, int index, int octet)
    {
        ByteAt(data, index);
        byte replacement = checked((byte)octet);
        byte[] copy = (byte[])data.Clone();
        copy[index] = replacement;
        return copy;
    }

    private static object ProvenNumber(Activity a, object left, object? right)
    {
        long x = Convert.ToInt64(left), y = Convert.ToInt64(right);
        unchecked
        {
            long value = a.Name switch
            {
                "Add" => x + y, "Sub" => x - y, "Mul" => x * y, "Narrow" => x,
                _ => throw new InvalidOperationException("Unexpected scalar proof.")
            };
            return a.Type == "int" ? (object)(int)value : value;
        }
    }

    // Views can only refer to our validated snapshot or a value created in this
    // invocation. The plan verifier forbids publishing the memory itself.
    internal static ReadOnlyMemory<byte> View(object value) =>
        value is OwnedColumn.Snapshot column ? column.View() :
        value is byte[] bytes ? bytes : (ReadOnlyMemory<byte>)value;

    private static string ResolveText(TextPieces parts, IterationSession? session) =>
        session == null ? parts.Flatten() : session.Resolve(parts);

    internal static object? Materialize(object? value, IterationSession? session = null) =>
        value is TextPieces text ? ResolveText(text, session) :
        value is BytePieces data ? data.ToArray(session?.Token ?? default, session?.ByteWork) :
        value is OwnedColumn.Snapshot column ? column.ToArray() : value;

    private static int ByteAt(ReadOnlyMemory<byte> value, int index) =>
        index >= 0 && index < value.Length ? value.Span[index] :
            throw new InvalidDataException("Byte index out of range.");

    internal static int ErrorCode(ScalarFailure kind) => kind switch
    {
        ScalarFailure.Overflow => 1, ScalarFailure.DivisionByZero => 2,
        ScalarFailure.Bounds => 3, ScalarFailure.Contract => 4,
        ScalarFailure.InvalidValue => 5, _ => throw new InvalidOperationException()
    };

    internal static object DefaultValue(string type) => type switch
    {
        "bool" => false, "int" => 0, "long" => 0L, "bytes" => Array.Empty<byte>(),
        "text" => "", "lines" => Array.Empty<string>(),
        _ when Integral.Extended(type) => Integral.FromNumber(type, 0),
        _ => throw new InvalidOperationException()
    };

    private static int CodePointAt(string text, int index)
    {
        if (index >= 0)
            foreach (var rune in text.EnumerateRunes())
                if (index-- == 0) return rune.Value;
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static object Apply(Activity a, object left, object? right) => a.Name switch
    {
        "Truth" => (int)left != 0,
        "Flag" => (bool)left ? 1 : 0,
        "Not" => !(bool)left,
        "Same" => Equals(left, right),
        "Different" => !Equals(left, right),
        "Copy" => left,
        "BitNot" or "BitAt" or "BitAtEnd" or "ConstU64" or "CastChecked" or "FormatPrimitive" =>
            Integral.Apply(a.Name, a.Type, left, right),
        _ when Integral.ExtendedType(left) != null => Integral.Apply(a.Name, a.Type, left, right),
        "AtMost" => Convert.ToInt64(left) <= Convert.ToInt64(right),
        "AtLeast" => Convert.ToInt64(left) >= Convert.ToInt64(right),
        "Greater" => Convert.ToInt64(left) > Convert.ToInt64(right),
        "CodePoint" => new Rune((int)left).ToString(),
        // The entry verifier requires a record input. Its owner has settled
        // before this point. A serial or publication edge still owes all fields.
        "RecordReady" => 1,
        "CountAppend" => OwnedColumn.AppendLength((int)left, (int)right!),
        "CountReplace" => OwnedColumn.ReplaceLength((int)left, (int)right!),
        "CodePointAt" => CodePointAt((string)left, (int)right!),
        "CodePointCount" => ((string)left).EnumerateRunes().Count(),
        "Utf8" => Bcl.Utf8((string)left),
        "DecodeUtf8" => Bcl.DecodeUtf8((byte[])left),
        "Hex" => Bcl.Hex((byte[])left),
        "Unhex" => Bcl.Unhex((string)left),
        "Base64" => Bcl.Base64((byte[])left),
        "Unbase64" => Bcl.Unbase64((string)left),
        "SplitLines" => Bcl.SplitLines((string)left),
        "JoinLines" => Bcl.JoinLines((string[])left),
        "TrimLines" => Bcl.TrimLines((string[])left),
        "NonEmpty" => Bcl.NonEmpty((string[])left),
        "Distinct" => Bcl.Distinct((string[])left),
        "Sort" => Bcl.Sort((string[])left),
        "Reverse" => Bcl.Reverse((string[])left),
        "Trim" => Bcl.Trim((string)left),
        "Concat" => Bcl.Concat((string)left, (string)right!),
        "ConcatBytes" => Bcl.ConcatBytes((byte[])left, (byte[])right!),
        "AppendLines" => Bcl.AppendLines((string[])left, (string[])right!),
        // Validated at ingress or construction. Strings are immutable.
        "Length" => ((string)left).Length,
        // A verified table is a read-only input. Retain is the only path
        // from a frozen slice into ordinary bounded owned byte storage.
        "ByteCount" when left is FrozenBytes table => table.Count,
        "ByteAt" when left is FrozenBytes table => table.ByteAt((int)right!),
        "Retain" when left is FrozenBytes table => table.ToArray(),
        "ByteCount" => View(left).Length,
        "ByteAt" => ByteAt(View(left), (int)right!),
        "Byte" => new byte[] { checked((byte)(int)left) },
        "Retain" => View(left).ToArray(),
        "Count" => Bcl.Count((string[])left),
        "ParseInt" => Bcl.ParseInt((string)left),
        "FormatInt" => Bcl.FormatInt((int)left),
        "FormatLong" => Bcl.FormatLong((long)left),
        _ => Number(a, left, right)
    };

    private static object Number(Activity a, object left, object? right)
    {
        long result = CheckedInteger.Apply(a.Name, a.Type, Convert.ToInt64(left), Convert.ToInt64(right));
        return a.Type == "int" ? (object)checked((int)result) : result;
    }
}
