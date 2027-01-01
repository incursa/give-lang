// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;
using Monad.MapExecution;

public static class LoopChecks
{
    private static ScalarPlan Compile(string source)
    {
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new(source, "Loop.gv")));
        return result.Scalar ?? throw new Exception(source + " " + string.Join(" ", result.Diagnostics));
    }

    private static FrozenTable Table(byte[] data, params (int Offset, int Count)[] windows)
    {
        var blob = new FrozenBlob(data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
        using var stream = new MemoryStream();
        var index = FrozenTable.Create(stream,
            [.. windows.Select(w => new FrozenBinding(blob, FrozenReference.RawBytesTypeId, w.Offset, w.Count))],
            _ => new MemoryStream(data, false), new());
        stream.Position = 0;
        return FrozenTable.Load(stream, index.Pin, new());
    }

    private static FrozenRunner Bind(ScalarPlan plan, FrozenTable table)
    {
        var reader = FrozenReader.Create(plan, table.Index);
        return new(reader, table, reader.Pin);
    }

    private static object Invoke(FrozenRunner runner, bool guided, object[] inputs, IterationOptions options,
        CancellationToken token = default) =>
        guided ? runner.Run(inputs, token, options) : runner.RunChecked(inputs, token, options);

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string test)
        {
            if (!ok) throw new Exception(test);
            checks++;
        }
        T Expect<T>(Action action, string message = "") where T : Exception
        {
            try { action(); }
            catch (T e) when (e.Message.Contains(message, StringComparison.Ordinal)) { checks++; return e; }
            throw new Exception($"Expected {typeof(T)} {message}");
        }

        const string fields = "record FrozenInput{bytes t0;bytes t1;int a0;}";
        const string walk = """
            int main(FrozenInput q){
                var s=0;
                foreach(var x in q.t0){
                    if(x==0){continue;}
                    if(x==q.a0){break;}
                    s=s+x+q.t1[0];
                }
                return s;
            }
            """;
        var plan = Compile(fields + walk);
        Check(plan.Input == "record.FrozenInput.t0.bytes.t1.bytes.a0.int", "input ABI");
        var pair = Table([77, 0, 2, 255, 9, 3], (1, 4), (5, 1));
        var reader = FrozenReader.Create(plan, pair.Index);
        Check(reader.Inputs is ["int"] && reader.References.Length == 2, "ordered slots");
        var runner = new FrozenRunner(reader, pair, reader.Pin);
        var changed = Compile(fields + walk.Replace("s+x+", "s-x+"));
        Expect<InvalidDataException>(() => new FrozenRunner(FrozenReader.Create(changed, pair.Index),
            pair, reader.Pin), "Unapproved");
        foreach (var (stop, result, visits) in new[] { (2, 0, 2), (255, 5, 3), (-1, 275, 4) })
        {
            var input = new PublishedRecord("FrozenInput", new Dictionary<string, object>
                { ["t0"] = new byte[] { 0, 2, 255, 9 }, ["t1"] = new byte[] { 3 }, ["a0"] = stop });
            var oracle = new List<IterationEvent>();
            Check(ScalarRunner.RunChecked(plan, input, default, new(visits, oracle.Add)).Equals(result), "owned");
            Check(oracle.Count == visits + 2 && oracle[0] is { Phase: IterationPhase.Open, Count: 4, Visits: 0 }
                && oracle[^1].Phase == IterationPhase.Close && oracle[^1].Visits == visits &&
                oracle.Skip(1).Take(visits).Select(e => e.Visits).SequenceEqual(Enumerable.Range(1, visits)), "trace");
            foreach (bool guided in new[] { false, true })
            {
                var events = new List<IterationEvent>();
                Check(Invoke(runner, guided, [stop], new(visits, events.Add)).Equals(result) &&
                    events.SequenceEqual(oracle), "checked trace parity");
            }
        }

        // Failures inside a demanded step stop traversal immediately and
        // preserve the different statuses of direct access and a checked slice.
        foreach (var (read, code) in new[] { ("ByteAt(q.t1,q.a0)", 5), ("q.t1[q.a0]", 3) })
        {
            var failed = Compile(fields + "IntResult main(FrozenInput q){var s=0;foreach(var x in q.t0){" +
                "if(x==0){continue;}s=s+" + read + ";}return Attempt(s);}");
            var bound = Bind(failed, pair);
            var input = new PublishedRecord("FrozenInput", new Dictionary<string, object>
                { ["t0"] = new byte[] { 0, 2, 255, 9 }, ["t1"] = new byte[] { 3 }, ["a0"] = 1 });
            var oracle = new List<IterationEvent>();
            var expected = (PublishedResult)ScalarRunner.RunChecked(failed, input, default, new(2, oracle.Add));
            Check(expected.Error == code && oracle[^1] is { Phase: IterationPhase.Close, Visits: 2 }, "error trace");
            foreach (bool guided in new[] { false, true })
            {
                var events = new List<IterationEvent>();
                Check(expected.Equals(Invoke(bound, guided, [1], new(2, events.Add))) &&
                    events.SequenceEqual(oracle), "step error parity");
            }
        }

        const string sum = "int main(bytes q){var s=0;foreach(var b in q){s=s+b;}return s;}";
        var direct = Compile(sum);
        var shortTable = Table([2, 3], (0, 2));
        var plain = Bind(direct, shortTable);
        Check(plain.Run().Equals(5) && plain.RunChecked().Equals(5), "no dynamic arguments");
        var empty = Bind(direct, Table([2, 3], (1, 0)));
        var twice = Bind(Compile("""
            int main(bytes q){
                var s=0;
                foreach(var b in q){s=s+b;}
                foreach(var b in q[..]){s=s+b;}
                return Recover(s,99);
            }
            """), shortTable);
        var dormant = Bind(Compile(fields + """
            int main(FrozenInput q){
                var s=0;
                var data=Require(q.a0>=0,q.t0);
                foreach(var x in data){if(x==0){continue;} s=s+ByteAt(q.t1,q.a0);}
                return if(q.a0==-2){7}else{s};
            }
            """), pair);
        var validated = Bind(Compile("""
            record FrozenInput{bytes t0;bytes t1;int a0;requires Positive;}
            bool Positive(bytes t0,bytes t1,int a0){return a0>0;}
            """ + walk), pair);
        var lazy = Bind(plan, Table([0, 2], (0, 2), (0, 0)));
        var owned = Bind(Compile("""
            int main(bytes q){
                var data=Retain(q[..]);
                var s=0;
                foreach(var x in q){s=s+Length(Hex(data));}
                return s;
            }
            """), shortTable);
        foreach (bool guided in new[] { false, true })
        {
            var events = new List<IterationEvent>();
            var zero = new IterationOptions(0, events.Add);
            Check(Invoke(dormant, guided, [-2], zero).Equals(7), "undemanded source");
            Expect<ContractException>(() => Invoke(dormant, guided, [-1], zero));
            Expect<ContractException>(() => Invoke(validated, guided, [0], zero));
            Expect<InvalidDataException>(() => Invoke(runner, guided, [2L], zero));
            Check(events.Count == 0, "validation before open");
            Check(Invoke(empty, guided, [], zero).Equals(0) &&
                events is [{ Phase: IterationPhase.Open, Count: 0 }, { Phase: IterationPhase.Close, Visits: 0 }], "empty");
            Check(Invoke(lazy, guided, [2], new(2)).Equals(0), "dormant bad index");
            Check(Invoke(owned, guided, [], new(2)).Equals(8), "owned capture");
            events.Clear();
            var quota = Expect<IterationLimitException>(() => Invoke(twice, guided, [], new(3, events.Add)));
            Check(quota.Limit == 3 && events.Where(e => e.Phase == IterationPhase.Close)
                .Select(e => e.Visits).SequenceEqual([2, 1]), "shared quota");
            var fault = new DivideByZeroException();
            Check(ReferenceEquals(fault, Expect<DivideByZeroException>(() => Invoke(twice, guided, [],
                new(4, e => { if (e.Phase == IterationPhase.Visit) throw fault; })))), "observer fault");
            using var stop = new CancellationTokenSource();
            events.Clear();
            Expect<OperationCanceledException>(() => Invoke(twice, guided, [], new(4, e =>
            {
                events.Add(e);
                if (e.Phase == IterationPhase.Visit) stop.Cancel();
            }), stop.Token));
            Check(events is [{ Phase: IterationPhase.Open }, { Phase: IterationPhase.Visit },
                { Phase: IterationPhase.Close, Visits: 1 }], "close on cancellation");
            Check(Invoke(twice, guided, [], new(4)).Equals(10), "fresh session");
        }

        // Reject dormant unsupported consumers, forwarding through a choice,
        // raw state on entry or exit and work outside the root byte-loop subset.
        foreach (var (source, reason) in new (string, string)[]
        {
            ("int main(bytes q){var s=0;foreach(var x in q){if(x<0){s=s+Length(Hex(q));}}return s;}", "Hex"),
            ("int main(bytes q){var s=0;foreach(var x in q){var y=if(x==0){Byte(1)}else{q};s=s+ByteCount(ReplaceByte(y,0,1));}return s;}", "ReplaceByte"),
            ("bytes main(bytes q){var s=q;foreach(var x in q){s=Byte(x);}return s;}", "seed"),
            ("bytes main(bytes q){var s=Byte(1);foreach(var x in q){s=q;}return s;}", "IterationResult"),
            ("int main(bytes q){var s=0;for(var i=0;i<3;i++){s=s+i;}return s;}", "root byte"),
            ("int main(bytes q){var s=0;foreach(var x in q){foreach(var y in q){s=s+x+y;}}return s;}", "root byte"),
            ("int main(bytes q){var s=0;var n=0;foreach(var x in q){s=s+x;n=n+1;}return s+n;}", "lazy"),
            ("int main(bytes q){return FoldBytes(q,0,Add);} int Add(int s,int x){return s+x;}", "folds")
        })
        {
            var negative = Compile(source);
            Expect<InvalidDataException>(() => FrozenReader.Create(negative, shortTable.Index), reason);
        }

        // Both calls use one checked step. The first or last may pass owned
        // bytes. Neither order can erase the other caller's frozen capture.
        var two = Compile("""
            int main(bytes q){
                var data=Retain(q[..]);
                var s=0;
                foreach(var x in q){s=s+Length(Hex(data));}
                foreach(var x in q){s=s+Length(Hex(q));}
                return s;
            }
            """);
        var calls = two.Body.Steps.Select(s => s.Activity).Where(a => Iteration.StepName(a.Name) != null).ToArray();
        foreach (bool reverse in new[] { false, true })
        {
            var body = Plan.Create([.. two.Body.Steps.Select(s =>
            {
                var a = s.Activity;
                if (Iteration.StepName(a.Name) == null) return a;
                int i = (a.Id == calls[0].Id) == reverse ? 1 : 0;
                return a with { Name = calls[0].Name, Inputs = a.Inputs.SetItem(2, calls[i].Inputs[2]) };
            })], two.Body.Result);
            var name = Iteration.StepName(calls[0].Name)!;
            var shared = new ScalarPlan(body, [new(name, two.Functions[name])]);
            Expect<InvalidDataException>(() => FrozenReader.Create(shared, shortTable.Index), "Hex");
        }

        const int size = 4 << 20;
        var bytes = new byte[size];
        bytes[0] = 9;
        bytes[^1] = 73;
        var large = Table(bytes, (0, size));
        var first = Bind(Compile("int main(bytes q){var s=0;foreach(var x in q){s=x;break;}return s;}"), large);
        var last = Bind(Compile(sum.Replace("in q)", "in q[4194303..])")), large);
        var full = Bind(direct, large);
        Expect<InvalidDataException>(() => ScalarRunner.RunChecked(direct, bytes), "1048576");
        foreach (bool guided in new[] { false, true })
        {
            var events = new List<IterationEvent>();
            Check(Invoke(first, guided, [], new(1, events.Add)).Equals(9) &&
                events is [{ Count: size }, { Phase: IterationPhase.Visit }, { Phase: IterationPhase.Close, Visits: 1 }],
                "large prefix");
            Check(Invoke(last, guided, [], new(1)).Equals(73), "large suffix");
            Expect<IterationLimitException>(() => Invoke(full, guided, [], new(2)));
        }
        // Exactly int.MaxValue at the owned cap. A bound imported from
        // ordinary bytes would incorrectly prove both checks for this table.
        foreach (var (expression, operation, error) in new[]
        {
            ("s+(2146435071+ByteCount(q))", "Add", 1),
            ("Require(ByteCount(q)<=1048576,s)", "Require", 4)
        })
        {
            var proof = Compile("IntResult main(bytes q){var s=0;foreach(var x in q){s=x;break;}return Attempt(" +
                expression + ");}");
            Check(proof.Proof.Checks.Any(c => c.Operation == operation) &&
                !proof.Proof.Checks.Any(c => c.Operation == operation && c.Proven), "unsound proof " + expression);
            var bound = Bind(proof, large);
            Check(Invoke(bound, false, [], new(1)) is PublishedResult result && result.Error == error &&
                result.Equals(Invoke(bound, true, [], new(1))), "large bound " + expression);
        }
        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            int stop = (i & 2) == 0 ? 255 : 2;
            var events = new List<IterationEvent>();
            int limit = stop == 255 ? 3 : 2;
            if (!Invoke(runner, i % 2 == 0, [stop], new(limit, events.Add)).Equals(stop == 255 ? 5 : 0) ||
                events[^1].Visits != limit) throw new Exception("shared invocation state");
        });
        return checks;
    }
}
