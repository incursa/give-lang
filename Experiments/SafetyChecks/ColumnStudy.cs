// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

// Evidence for a test only. No transfer is installed in ScalarProof or the runner.
internal static class ColumnStudy
{
    internal readonly record struct Site(string Function, int Visit, int Slot, string Operation);
    internal sealed record Read(Site Site, int? Count, SafetyRange? Index, ScalarFailure? Failure);
    internal sealed record Witness(int Input, Site Site, ScalarFailure Failure);
    internal sealed record Part(SafetyRange Inputs, ImmutableArray<Read> Reads, Witness? Failure);
    internal sealed record Report(SafetyVerdict Verdict, ImmutableArray<Part> Cover, long Steps, long Bytes);

    private sealed class Unknown : Exception;
    private sealed class Split(int at) : Exception { public int At => at; }
    private sealed class Failed(Site site, ScalarFailure kind) : Exception
    {
        public Site Site => site;
        public ScalarFailure Kind => kind;
    }

    internal static Report Analyze(ReadOnlySpan<byte> document, int steps = 50000, int bytes = 4 << 20)
    {
        var work = new Work(steps, bytes);
        try
        {
            if (steps is < 1 or > 500000 || bytes is < 1 or > (16 << 20) ||
                document.Length is 0 or > (256 << 10)) throw new Unknown();
            // Snapshot, read and canonical comparison. The ordinary verifier
            // checks every slot. It does not validate the column payloads.
            work.Charge(1 + (document.Length + 63) / 64, 3L * document.Length);
            var frozen = document.ToArray();
            var program = ScalarPlan.Read(frozen);
            if (program.Version != ScalarPlan.ColumnsSchema ||
                !frozen.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(program.Write()))) throw new Unknown();
            return new Query(program, work).Run();
        }
        catch (Exception e) when (e is Unknown or InvalidDataException)
        {
            return new(SafetyVerdict.Unknown, [], work.Steps, work.Bytes);
        }
    }

    private sealed class Work(long stepLimit, long byteLimit)
    {
        public long Steps { get; private set; }
        public long Bytes { get; private set; }
        public void Charge(long steps, long bytes = 0)
        {
            if (steps > stepLimit - Steps || bytes > byteLimit - Bytes) throw new Unknown();
            Steps += steps;
            Bytes += bytes;
        }
    }

    // Offset exists only for a translation of the original input. Never
    // invert an arbitrary interval or narrow a parameter to satisfy an access.
    private readonly record struct Value(int Lo, int Hi, long? Offset = null, ByteConstant? Literal = null)
    {
        public bool Exact => Lo == Hi;
        public static Value Point(int n) => new(n, n);
        public static Value Bit(bool b) => Point(b ? 1 : 0);
        public Exception Cut(int pivot) => Offset is long k && pivot - k is >= int.MinValue and <= int.MaxValue
            ? new Split((int)(pivot - k)) : new Unknown();
        public bool Truth() => Lo > 0 || Hi < 0 || (Exact ? false : throw Cut(0));
    }

    private sealed class Query(ScalarPlan program, Work work)
    {
        private long replaySteps, replayBytes;
        private int visits;
        private readonly List<Read> reads = [];

        public Report Run()
        {
            if (program.Input is not ("int" or "char") || program.Output is not ("int" or "bool"))
                throw new Unknown();
            Admit(program.Body, false);
            foreach (var body in program.Functions.Values) Admit(body, true);

            var pending = new Stack<SafetyRange>();
            if (program.Input == "char")
            {
                pending.Push(new(0xe000, 0x10ffff));
                pending.Push(new(0, 0xd7ff));
            }
            else pending.Push(new(int.MinValue, int.MaxValue));
            var parts = ImmutableArray.CreateBuilder<Part>();
            while (pending.TryPop(out var range))
            {
                work.Charge(1);
                reads.Clear();
                Witness? witness = null;
                try { Evaluate(program.Body, "main", -1, new(range.Low, range.High, 0), out _); }
                catch (Split split)
                {
                    int n = split.At;
                    if (range.Low == range.High || n < range.Low || n > range.High) throw new Unknown();
                    if (range.High > n) pending.Push(new(n + 1, range.High));
                    pending.Push(new(n,n));
                    if (range.Low < n) pending.Push(new(range.Low, n - 1));
                    continue;
                }
                catch (Failed failure)
                {
                    // TraceChecked is unmetered. Reserve the entire admitted
                    // graph, including every possible visit and literal scan.
                    work.Charge(replaySteps, replayBytes);
                    object input = program.Input == "char" ? (object)new Rune(range.Low) : range.Low;
                    var trace = ScalarRunner.TraceChecked(program, input);
                    var first = trace.Events.FirstOrDefault(e => e.Phase == "fault");
                    if (trace.Truncated || first == null || trace.Failure != failure.Kind ||
                        first.Value != failure.Kind.ToString() || first.HandledBy != null ||
                        new Site(first.Function, first.Iteration, first.Slot, first.Operation) != failure.Site)
                        throw new Unknown();
                    witness = new(range.Low, failure.Site, failure.Kind);
                }
                parts.Add(new(range, [.. reads], witness));
            }
            var verdict = parts.Any(p => p.Failure != null) ? SafetyVerdict.Witness : SafetyVerdict.Proved;
            return new(verdict, parts.ToImmutable(), work.Steps, work.Bytes);
        }

        // One counted loop, no captures, recursion, recovery or external work.
        // Even a dormant operation must be in the replay-safe vocabulary.
        private bool loop;
        private void Admit(Plan body, bool step)
        {
            if (body.Roots is not [var root] || root != body.Result) throw new Unknown();
            int frames = step ? visits : 1;
            foreach (var s in body.Steps)
            {
                var a = s.Activity;
                int cost = 1 + a.Inputs.Length + a.Guards.Length + a.After.Length;
                work.Charge(cost);
                replaySteps += (long)frames * cost;
                if (a.Effect != Effect.Pure || s.Previous != null || !s.Predecessors.IsDefault ||
                    a.Type is not ("int" or "char" or "bytes" or "bool" or "iteration.int")) throw new Unknown();
                if (a.Name.StartsWith("Iterate.", StringComparison.Ordinal))
                {
                    if (loop || step || a.Type != "int" || a.Inputs is not [var count, _]) throw new Unknown();
                    loop = true;
                    var bound = body.Steps[count - 1].Activity;
                    visits = bound switch
                    {
                        { Name: "Const", Literal: int n } => Math.Max(0, n),
                        // A valid int item occupies four bytes. A malformed
                        // input cannot get past Count to start a visit.
                        { Name: "ColumnCount.int", Inputs: [var slot] } when
                            body.Steps[slot - 1].Activity.Bytes is { } literal => literal.Length / 4,
                        _ => throw new Unknown()
                    };
                    if (visits > 128) throw new Unknown();
                }
                else if (a.Name is "Bytes") replayBytes += (long)frames * a.Bytes!.Length;
                else if (a.Name is "ColumnCount.int" or "ColumnGet.int" or "ColumnCount.bool" or "ColumnGet.bool")
                    replayBytes += (long)frames * program.ConstantBytes;
                else if (a.Name is not ("Parameter" or "Const" or "Copy" or "Select" or "Truth" or "Flag" or
                    "Not" or "Require" or "Same" or "Different" or "Less" or "AtMost" or "Greater" or "AtLeast" or
                    "Add" or "Sub" or "Div" or "BitAnd" or "BitOr" or "Ushr" or "BlockResult" or "IterationResult") &&
                    !(a.Name == "CastChecked" && a.Type == "int" &&
                      body.Steps[a.Inputs[0]-1].Activity.Type == "char")) throw new Unknown();
            }
        }

        private Value Evaluate(Plan body, string function, int visit, Value first, out bool stop)
        {
            work.Charge(1 + body.Steps.Length);
            var values = new Value?[body.Steps.Length + 1];
            var skipped = new bool[values.Length];
            bool ended = false;
            var result = Get(body.Result);
            stop = ended;
            return result;

            Value Get(int id, bool completion = false)
            {
                work.Charge(1);
                if (values[id] is { } saved) return saved;
                if (skipped[id]) return completion ? default : throw new Unknown();
                var a = body.Steps[id - 1].Activity;
                foreach (int g in a.Guards)
                    if (Get(Math.Abs(g)).Truth() != (g > 0))
                    {
                        skipped[id] = true;
                        return completion ? default : throw new Unknown();
                    }
                foreach (int prior in a.After) Get(prior, true);
                var value = Apply(a);
                values[id] = value;
                return value;
            }

            Value Apply(Activity a)
            {
                var site = new Site(function, visit, a.Id, a.Name);
                if (a.Name == "Parameter") return a.Id == 1 ? first : Value.Point(visit);
                if (a.Name == "Const") return Value.Point(a.Literal!.Value);
                if (a.Name == "Bytes") return new(0, 0, Literal: a.Bytes);
                var x = Get(a.Inputs[0]);
                switch (a.Name)
                {
                    case "Copy": case "CastChecked": case "Flag": return x;
                    case "Truth": return Value.Bit(x.Truth());
                    case "Not": return Value.Bit(!x.Truth());
                    case "Select": return Get(a.Inputs[x.Truth() ? 1 : 2]);
                    case "Require":
                        if (!x.Truth()) throw new Failed(site, ScalarFailure.Contract);
                        return Get(a.Inputs[1]);
                    case "IterationResult": case "BlockResult":
                        ended = x.Truth();
                        return Get(a.Inputs[1]);
                }
                if (ColumnOperation.TryParse(a.Name, out _, out string port))
                    return Column(site, port, x.Literal ?? throw new Unknown(),
                        a.Inputs.Length == 2 ? Get(a.Inputs[1]) : null);
                var y = Get(a.Inputs[1]);
                if (Iteration.StepName(a.Name) is { } name)
                {
                    if (!x.Exact || x.Hi > visits) throw new Unknown();
                    for (int i = 0; i < x.Hi; i++)
                    {
                        y = Evaluate(program.Functions[name], name, i, y, out bool done);
                        if (done) break;
                    }
                    return y;
                }
                return Binary(site, x, y);
            }
        }

        private Value Column(Site site, string port, ByteConstant literal, Value? index)
        {
            SafetyRange? bounds = index is { } input ? new(input.Lo, input.Hi) : null;
            // Count validates the entire exact-type encoding, including
            // the unused suffix, before there can be a bounds verdict.
            work.Charge(1, literal.Length);
            var data = literal.ToArray();
            int count;
            try { count = OwnedColumn.Count(port, data, n => work.Charge(1, n)); }
            catch (InvalidDataException)
            {
                reads.Add(new(site, null, bounds, ScalarFailure.InvalidValue));
                throw new Failed(site, ScalarFailure.InvalidValue);
            }
            if (index is { } x)
            {
                if (x.Hi < 0 || x.Lo >= count || count == 0)
                {
                    reads.Add(new(site, count, bounds, ScalarFailure.Bounds));
                    throw new Failed(site, ScalarFailure.Bounds);
                }
                if (x.Lo < 0) throw x.Cut(0);
                if (x.Hi >= count) throw x.Cut(count);
            }
            reads.Add(new(site, count, bounds, null));
            if (index == null) return Value.Point(count);
            if (!index.Value.Exact) return port == "bool" ? new(0,1) : new(int.MinValue, int.MaxValue);
            var value = OwnedColumn.Get(port, data, index.Value.Lo, n => work.Charge(1, n));
            return value is bool b ? Value.Bit(b) : Value.Point((int)value);
        }

        private static Value Binary(Site site, Value x, Value y)
        {
            switch (site.Operation)
            {
                case "BitAnd" when y.Exact && y.Lo >= 0:
                    return x.Exact ? Value.Point(x.Lo & y.Lo) : new(0, y.Lo);
                case "BitOr" when x.Exact && y.Exact: return Value.Point(x.Lo | y.Lo);
                case "Ushr" when y.Exact && y.Lo is >= 1 and < 32:
                    return x.Exact ? Value.Point(x.Lo >>> y.Lo) : new(0, -1 >>> y.Lo);
                case "Add": case "Sub":
                    bool add = site.Operation == "Add";
                    long low = add ? (long)x.Lo + y.Lo : (long)x.Lo - y.Hi;
                    long high = add ? (long)x.Hi + y.Hi : (long)x.Hi - y.Lo;
                    if (low > int.MaxValue || high < int.MinValue) throw new Failed(site, ScalarFailure.Overflow);
                    if (low < int.MinValue || high > int.MaxValue) throw new Unknown();
                    return new((int)low, (int)high, y.Exact ? x.Offset + (add ? (long)y.Lo : -(long)y.Lo) : null);
                case "Div":
                    if (!y.Truth()) throw new Failed(site, ScalarFailure.DivisionByZero);
                    if (x.Lo == int.MinValue && y.Lo <= -1 && y.Hi >= -1)
                    {
                        if (!y.Exact) throw y.Cut(-1);
                        if (!x.Exact) throw x.Cut(int.MinValue);
                        throw new Failed(site, ScalarFailure.Overflow);
                    }
                    return x.Exact && y.Exact ? Value.Point(x.Lo / y.Lo) : new(int.MinValue, int.MaxValue);
                case "Same": case "Different": case "Less": case "AtMost": case "Greater": case "AtLeast":
                    int order = x.Hi < y.Lo ? -1 : x.Lo > y.Hi ? 1 :
                        x.Exact && y.Exact ? 0 : throw (y.Exact ? x.Cut(y.Lo) :
                            x.Exact ? y.Cut(x.Lo) : new Unknown());
                    return Value.Bit(site.Operation switch
                    {
                        "Same" => order == 0, "Different" => order != 0, "Less" => order < 0,
                        "AtMost" => order <= 0, "Greater" => order > 0, _ => order >= 0
                    });
                default: throw new Unknown();
            }
        }
    }
}
