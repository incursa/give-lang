// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class CountedStartChecks
{
    private static int checks;

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception("Counted start: " + why);
        checks++;
    }

    private static void Reject(Action operation, string label)
    {
        try { operation(); }
        catch (InvalidDataException) { checks++; return; }
        throw new Exception("Admitted " + label);
    }

    private static object Observe(Func<object> operation)
    {
        try { return operation(); }
        catch (Exception error) when (ScalarRunner.Classify(error) is { } failure) { return failure; }
        catch (IterationLimitException ex) { return ("limit", ex.Limit); }
    }

    private delegate object Invoke(int n, CancellationToken token, IterationOptions options);

    private static IEnumerable<Invoke> Engines(EntryPackage package, string entry)
    {
        foreach (bool specialize in new[] { false, true })
        {
            var model = EntryPackage.Read((specialize ? GiveSpecialization.Apply(package) : package).Write());
            var bound = model.Link([entry], [])[entry];
            var runner = new EntryRunner(bound, (_, _) => throw new Exception("unexpected host"));
            var suspended = new AsyncEntryRunner(bound, (_, _, _) => throw new Exception("unexpected async host"));
            var emitted = CompiledColumns.Compile(model);
            yield return (n, t, o) => runner.RunChecked([n], t, o);
            yield return (n, t, o) => runner.Run([n], t, o);
            yield return (n, t, o) => suspended.RunCheckedAsync([n], t, o).GetAwaiter().GetResult();
            yield return (n, t, o) => suspended.RunAsync([n], t, o).GetAwaiter().GetResult();
            yield return (n, t, o) => emitted.Run([n], t, o);
        }
    }

    private static IEnumerable<Invoke> Engines(string body)
    {
        SourceText plain = new("int main(int n) {" + body + "}", "Window.gv");
        var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(plain));
        var plan = result.Scalar ?? throw new Exception(body + "\n" + string.Join("\n", result.Diagnostics));
        Check(plan.Version == ScalarPlan.CountedRangeSchema, "scalar feature");
        var wire = plan.Write();
        var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(wire));
        Check(scalar.Write() == wire, "scalar wire");
        Reject(() => ScalarPlan.Read(Encoding.UTF8.GetBytes(wire.Replace(plan.Version, ScalarPlan.LengthSchema))), "scalar downgrade");
        yield return (n, t, o) => ScalarRunner.RunChecked(scalar, n, t, o);
        yield return (n, t, o) => ScalarRunner.Run(scalar, n, t, o);

        var package = new GivePackage([new("namespace Window; public " + plain.Text, plain.Path)]).Model;
        Check(package.Version == EntryPackage.CountedRangeSchema, "entry feature");
        var text = Encoding.UTF8.GetString(package.Write());
        Reject(() => EntryPackage.Read(Encoding.UTF8.GetBytes(text.Replace(package.Version, EntryPackage.ForeignFieldSchema))), "entry downgrade");
        foreach (var run in Engines(package, "Window.main")) yield return run;
    }

    private static void Compare(string body, Func<int, object> oracle, params int[] inputs)
    {
        foreach (var run in Engines(body))
        foreach (int input in inputs)
        {
            var actual = Observe(() => run(input, default, new(100)));
            Check(actual.Equals(oracle(input)), $"{body} at {input}: {actual} vs {oracle(input)}");
        }
    }

    internal static void Run()
    {
        Compare("var sum=0; for(int i=n;i<5;i++){sum=sum+i;} return sum;",
            n => n >= 5 ? 0 : Enumerable.Range(n, 5 - n).Sum(), -9, -3, -1, 0, 1, 3, 5, 99, int.MaxValue);
        Compare("var sum=n; for(var i=sum;i<6;i++){if(i<0){continue;} if(i==4){break;} sum=sum+i;} return sum;",
            n => n >= 6 ? n : n + Enumerable.Range(n, 6-n).Where(i => i >= 0).TakeWhile(i => i != 4).Sum(),
            -5, -1, 0, 2, 4, 5, 6, int.MaxValue);
        Compare("var sum=0; for(var i=n;i<4;i++){for(var j=i+1;j<6;j++){sum=sum+j;}} return sum;",
            n => { int sum=0; for(int i=n;i<4;i++) for(int j=i+1;j<6;j++) sum+=j; return sum; }, -2, 0, 1, 4);
        Compare("var sum=0; for(var i=0+n;i<3;i++){sum=sum+1/(i-n);} return sum;",
            n => n < 3 ? ScalarFailure.DivisionByZero : (object)0, -2, 0, 3, 4);
        Compare("var sum=0; for(var i=0-2;i<n;i++){sum=sum+i;} return sum;",
            n => n <= -2 ? 0 : Enumerable.Range(-2,n+2).Sum(), int.MinValue, -2, -1, 0, 2);
        Compare("var sum=1/(n-n); for(var i=Require(n!=0,n);i<n+2147483647;i++){sum=sum+1;} return sum;",
            n => n == 0 ? ScalarFailure.Contract : n == 1 ? ScalarFailure.Overflow : ScalarFailure.DivisionByZero, -1, 0, 1);
        Compare("var sum=7; for(var i=n;i<2147483647;i++){sum=i;break;} return sum;",
            n => n == int.MaxValue ? 7 : n, int.MinValue, -1, 0, int.MaxValue-1, int.MaxValue);
        Limits();
        Modules();
        Effects();
        Cursors();
        TailCalls();
        Console.WriteLine($"PASS {checks} signed loop start, visit, failure, pin and ordered host checks");
    }

    private static void Limits()
    {
        const string body = "for(var i=n;i<2147483647;i++){if(i==n){return i;}} return 7;";
        foreach (var run in Engines(body))
        {
            var events = new List<IterationEvent>();
            var result = run(int.MinValue, default, new(1, events.Add));
            Check(result.Equals(int.MinValue) && events is [{ Phase: IterationPhase.Open },
                { Phase: IterationPhase.Visit }, { Phase: IterationPhase.Close, ExactVisits: 1 }] &&
                events.All(e => e.Count == -1 && e.ExactCount == uint.MaxValue && e.HasKnownCount),
                "full signed range should return at its first visit");
            events.Clear();
            Check(Observe(() => run(int.MinValue, default, new(0, events.Add))).Equals(("limit", 0L)) &&
                events is [{ Phase: IterationPhase.Open }, { Phase: IterationPhase.Close, Visits: 0 }],
                "empty quota");
            events.Clear();
            Check(run(int.MaxValue, default, new(0, events.Add)).Equals(7) &&
                events is [{ Count: 0 }, { Count: 0, Visits: 0 }], "empty window");
            using var cts = new CancellationTokenSource();
            events.Clear();
            try
            {
                run(-1, cts.Token, new(1, e => { events.Add(e); if (e.Phase == IterationPhase.Visit) cts.Cancel(); }));
                throw new Exception("Lost cancellation");
            }
            catch (OperationCanceledException e)
            {
                Check(e.CancellationToken == cts.Token && events[^1].Phase == IterationPhase.Close, "cancellation and release");
            }
        }
    }

    private static void Modules()
    {
        const string source = """
            namespace Choices;
            public T First<T>(T[] rows,int start,T fallback) {
                for (var i=start;i<Count(rows);i++) {
                    if (i<0) { continue; }
                    return rows[i];
                }
                return fallback;
            }
            """;
        SourceText library = new(source, "Choices.gv");
        SourceText client = new("""
            namespace Client;
            import Choices;
            private record Row { int position; int unused; }
            public int main(int n) {
                var data=Append(Append(Row[](),Row(12,n)),Row(19,0));
                return First(data,n,Row(42,1/(n-n))).position;
            }
            """, "Client.gv");
        var bytes = GiveModule.Create("Choices", [library]).Write();
        var text = Encoding.UTF8.GetString(bytes);
        Check(text.Contains("""["genericStatements","countedStart"]"""), "both features");
        var pin = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        foreach (var replacement in new[] { "", ",\"countedStart\",\"countedStart\"", ",\"other\"" })
        {
            var changed = Encoding.UTF8.GetBytes(text.Replace(",\"countedStart\"", replacement));
            Reject(() => GiveModule.Read(changed, Convert.ToHexStringLower(SHA256.HashData(changed))), "altered feature set");
        }
        var direct = new GivePackage([client, library]).Model;
        var loaded = new GivePackage([client], modules: [pin]).Model;
        Check(direct.Write().SequenceEqual(loaded.Write()), "retained source and pin");
        foreach (var run in Engines(loaded, "Client.main"))
        foreach (int n in new[] { -2, 0, 1, 2, int.MaxValue })
            Check(run(n, default, new(4)).Equals(n < 1 ? 12 : n == 1 ? 19 : 42), $"generic row at {n}");
        SourceText ordinary = new("""
            namespace Cuts;
            public int Total(int first) {
                var total=0;
                for (var k=first;k<3;k++){total=total+k;}
                return total;
            }
            """, "Cuts.gv");
        var simple = GiveModule.Create("Cuts", [ordinary]).Write();
        Check(Encoding.UTF8.GetString(simple).Contains("""["countedStart"]""") &&
            GiveModule.Read(simple, Convert.ToHexStringLower(SHA256.HashData(simple))).Write().SequenceEqual(simple),
            "ordinary range pin");
    }

    private static void Effects()
    {
        var model = new GivePackage([new("""
            namespace Ticket;
            read int From(int n);
            read int Until(int n);
            ordered log int Visit(int i);
            public int main(int n) {
                var total=0;
                for (int i=From(n);i<Until(n);i++){
                    if (i<0) { continue; }
                    if (i==2) { break; }
                    var write=Visit(i);
                    total=total+i;
                }
                return total;
            }
            """, "Ticket.gv")]).Model;
        foreach (var package in new[] { model, GiveSpecialization.Apply(model) })
        {
            var route = EntryPackage.Read(package.Write()).Link(["Ticket.main"], [
                new HostBinding(new("host.Ticket.From", ["int"], "int", Effect.Read)),
                new HostBinding(new("host.Ticket.Until", ["int"], "int", Effect.Read)),
                new HostBinding(new("host.Ticket.Visit", ["int"], "int", Effect.Ordered, "log"), "log")
            ])["Ticket.main"];
            foreach (var (input,expected) in new[] { (-1,"From,Until,0,1"), (1,"From,Until,1"), (4,"From,Until") })
            {
                List<string> calls = [];
                var runner = new EntryRunner(route, (binding, args) =>
                {
                    string name = binding.Contract.Name.Split('.')[2];
                    calls.Add(name == "Visit" ? args[0].ToString()! : name);
                    return name == "Until" ? 4 : (int)args[0];
                });
                foreach (bool prepared in new[] { false, true })
                {
                    calls.Clear();
                    var actual = prepared ? runner.Run([input]) : runner.RunChecked([input]);
                    Check(actual.Equals(input < 2 ? 1 : 0) && string.Join(",", calls) == expected, "header and visits");
                }
            }
        }
    }
}
