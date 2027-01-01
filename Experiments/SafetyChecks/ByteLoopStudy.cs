// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Test-only analysis of (fixed-length bytes, unrestricted long) -> long.
// Track byte and view lengths, never byte contents. Only the signed input
// can cause a split. No source names or literal thresholds drive inference.
internal static class ByteLoopStudy
{
    internal readonly record struct Range(long Low, long High, bool Input = false)
    {
        public static Range Point(long value) => new(value, value);
        public long Exact => Low == High ? Low : throw new Unknown();
        public bool Truth => Low > 0 || High < 0 || (Exact != 0);
    }
    internal sealed record Fact(string Method, int Slot, string Operation, Range Result);
    internal sealed record Leaf(Range Domain, ImmutableArray<Fact> Evidence, string? Rejection,
        long? CheckedLimit, int Visits);
    private sealed class Unknown : Exception;
    private sealed class Reject(string method) : Exception(method);
    private sealed class Cut(long end) : Exception
    {
        public long End => end;
    }

    internal static ImmutableArray<Leaf> Analyze(EntryPackage package, string entry, int length, int budget = 50000)
    {
        try
        {
            var root = package.Analyze(entry);
            if (length is < 0 or > 4096 || budget is < 0 or > 500000 || package.Library != null ||
                root.Inputs is not ["bytes","long"] || root.Output != "long") return default;
            var bodies = new Dictionary<string,EntrySummary>(StringComparer.Ordinal);
            void Spend(int work)
            {
                if (budget < work) throw new Unknown();
                budget -= work;
            }
            foreach (var body in root.Dependencies.Append(root))
            {
                if (body.Plan.Roots is not [var result] || result != body.Plan.Result) return default;
                foreach (var step in body.Plan.Steps)
                {
                    var a = step.Activity;
                    Spend(1 + a.Inputs.Length + a.Guards.Length + a.After.Length);
                    if (step.Previous != null || !step.Predecessors.IsDefault || a.Effect != Effect.Pure ||
                        a.Type is not ("int" or "long" or "bool" or "view" or "bytes" or "iteration.long") ||
                        !(a.Name is "Parameter" or "Copy" or "Const" or "Const64" or "Widen" or "Select"
                            or "Truth" or "Flag" or "Require" or "Same" or "AtLeast" or "AtMost" or "Add"
                            or "Mul" or "Mod" or "BitAnd" or "BitXor" or "BitOr" or "Ushr" or "Shl"
                            or "Slice" or "ByteAt" or "ByteCount" or "IterationResult" ||
                            a.Name.StartsWith("call.",StringComparison.Ordinal) ||
                            a.Name.StartsWith("Iterate.",StringComparison.Ordinal))) return default;
                }
                bodies.Add(body.Name,body);
            }
            var pending = new Stack<Range>();
            pending.Push(new(long.MinValue,long.MaxValue,true));
            var cover = ImmutableArray.CreateBuilder<Leaf>();
            var evidence = ImmutableArray.CreateBuilder<Fact>();
            int visits = 0, depth = 0;
            EntryRunner? runner = null;
            while (pending.TryPop(out var domain))
            {
                visits = 0;
                evidence.Clear();
                try
                {
                    Invoke(root, i => i == 0 ? Range.Point(length) : domain);
                    cover.Add(new(domain,evidence.ToImmutable(),null,null,visits));
                }
                catch (Cut cut)
                {
                    if (cut.End < domain.Low || cut.End >= domain.High) return default;
                    pending.Push(new(cut.End+1,domain.High,true));
                    pending.Push(new(domain.Low,cut.End,true));
                }
                catch (Reject failure)
                {
                    // The entry scheduler can settle other strict siblings on
                    // failure. Bound its independent replay, including all visits.
                    Spend(length);
                    runner ??= new EntryRunner(package.Link([entry],[])[entry],(_,_) => throw new Unknown());
                    var meter = new CheckedWorkMeter(new(budget,budget,0));
                    long witness = domain.High < 0 ? domain.High : domain.Low;
                    try { runner.RunChecked([new byte[length],witness], default, null, meter); }
                    catch (ContractException)
                    {
                        Spend(checked((int)(meter.Used.Slots + meter.Used.Iterations)));
                        if (meter.Used.Iterations != visits) return default;
                        cover.Add(new(domain,evidence.ToImmutable(),failure.Message,witness,visits));
                        continue;
                    }
                    return default;
                }
            }
            return cover.ToImmutable();

            Range Invoke(EntrySummary method, Func<int,Range> parameter)
            {
                var plan = method.Plan;
                Spend(plan.Steps.Length + 1);
                var cache = new Range?[plan.Steps.Length + 1];
                var skipped = new HashSet<int>();
                return Read(plan.Result) ?? throw new Unknown();

                Range? Read(int id)
                {
                    Spend(1);
                    if (++depth > 96) throw new Unknown();
                    try
                    {
                        if (skipped.Contains(id)) return null;
                        if (cache[id] is { } found) return found;
                        var a = plan.Steps[id-1].Activity;
                        foreach (int guard in a.Guards)
                            if ((Read(Math.Abs(guard)) ?? throw new Unknown()).Truth != (guard > 0))
                            {
                                skipped.Add(id);
                                return null;
                            }
                        foreach (int prior in a.After) Read(prior);
                        Range Arg(int i) => Read(a.Inputs[i]) ?? throw new Unknown();
                        Range Compute()
                        {
                            if (a.Name == "Parameter") return parameter(id-1);
                            if (a.Name == "Const") return Range.Point(a.Literal!.Value);
                            if (a.Name.StartsWith("call.",StringComparison.Ordinal))
                                return Invoke(bodies[a.Name[5..]], Arg);
                            var x = Arg(0);
                            switch (a.Name)
                            {
                                case "Select": return Arg(x.Truth ? 1 : 2);
                                case "Require": return x.Truth ? Arg(1) : throw new Reject(method.Name);
                                case "Copy": case "Widen": case "ByteCount": case "Flag": return x;
                                case "Truth": return Range.Point(x.Truth ? 1 : 0);
                                case "IterationResult": return !x.Truth ? Arg(1) : throw new Unknown();
                            }
                            if (a.Name.StartsWith("Iterate.",StringComparison.Ordinal))
                            {
                                var state = Arg(1);
                                var step = bodies[a.Name[8..]];
                                for (int index = 0; index < x.Exact; index++)
                                {
                                    Spend(1);
                                    visits++;
                                    state = Invoke(step, i => i switch
                                    {
                                        0 => state, 1 => Range.Point(index), _ => Arg(i)
                                    });
                                }
                                return state;
                            }
                            var y = Arg(1);
                            switch (a.Name)
                            {
                                case "Const64": return Range.Point((x.Exact << 32) | unchecked((uint)y.Exact));
                                case "Same":
                                    if (x.High < y.Low || y.High < x.Low) return Range.Point(0);
                                    return Range.Point(x.Exact == y.Exact ? 1 : 0);
                                case "AtLeast":
                                    if (x.Low >= y.High) return Range.Point(1);
                                    if (x.High < y.Low) return Range.Point(0);
                                    if (x.Input && y.Exact > long.MinValue) throw new Cut(y.Low-1);
                                    throw new Unknown();
                                case "AtMost":
                                    if (x.High <= y.Low) return Range.Point(1);
                                    if (x.Low > y.High) return Range.Point(0);
                                    if (x.Input) throw new Cut(y.Exact);
                                    throw new Unknown();
                                case "ByteAt" when y.Low >= 0 && y.High < x.Low: return new(0,255);
                                case "Slice":
                                    var size = Arg(2);
                                    if (y.Low < 0 || size.Low < 0 || y.High + size.High > x.Low) throw new Unknown();
                                    return size;
                                case "Mod" when x.Low >= 0 && y.Low > 0: return new(0, Math.Min(x.High,y.High-1));
                                case "Ushr" when a.Type == "long" && y.Exact is > 0 and < 64:
                                    return new(0,-1L >>> (int)y.Low);
                                case "BitOr": case "BitAnd": case "BitXor":
                                    return a.Type == "long" ? new(long.MinValue,long.MaxValue) : new(int.MinValue,int.MaxValue);
                                case "Shl" when a.Type == "long" && y.Low >= 0 && y.High < 64:
                                    return new(long.MinValue,long.MaxValue);
                                case "Add": return Checked(a.Type,(Int128)x.Low+y.Low,(Int128)x.High+y.High);
                                case "Mul" when x.Low >= 0 && y.Low >= 0:
                                    return Checked(a.Type,(Int128)x.Low*y.Low,(Int128)x.High*y.High);
                                default: throw new Unknown();
                            }
                        }
                        var value = Compute();
                        evidence.Add(new(method.Name,id,a.Name,value));
                        return cache[id] = value;
                    }
                    finally { depth--; }
                }
            }
        }
        catch (Exception e) when (e is Unknown or CheckedWorkLimitException or InvalidDataException) { return default; }
    }

    private static Range Checked(string type, Int128 low, Int128 high)
    {
        if (low < (type == "long" ? long.MinValue : int.MinValue) ||
            high > (type == "long" ? long.MaxValue : int.MaxValue)) throw new Unknown();
        return new((long)low,(long)high);
    }

    internal static void Test()
    {
        var file = Path.Combine(AppContext.BaseDirectory,"../../../../../examples/fastid/Generation.gv");
        string text = File.ReadAllText(file);
        const string entry = "Incursa.Ids.FromGuid";
        static EntryPackage Build(string source) => new GivePackage([new(source,"Generation.gv")], entries:[entry]).Model;
        static void Check(bool valid) { if (!valid) throw new Exception("Byte-loop inference"); }
        var model = Build(text);
        var result = Analyze(model,entry,16);
        const long max = (1L << 34)-1;
        Check(result is [
            { Domain.Low: long.MinValue, Domain.High: -1, CheckedLimit: -1, Visits: 0, Rejection: "Incursa.Ids.Constrain" },
            { Domain.Low: 0, Domain.High: max, Visits: 16, Rejection: null },
            { Domain.Low: max+1, Domain.High: long.MaxValue, CheckedLimit: max+1, Visits: 0, Rejection: "Incursa.Ids.Constrain" }]);
        var good = result[1].Evidence;
        Check(good.Count(f => f.Operation == "ByteAt") == 16 &&
            good.Single(f => f.Operation == "Mod").Result == new Range(0,max) &&
            good.Single(f => f.Operation == "Ushr").Result == new Range(0,max) &&
            good.Single(f => f.Operation == "Add" && f.Method.EndsWith(".Constrain", StringComparison.Ordinal))
                .Result == new Range(1,max+1) && good.Count(f => f.Operation == "Require") == 3);
        var checkedRunner = new EntryRunner(model.Link([entry],[])[entry],(_,_) => throw new Exception());
        foreach (var pattern in new[] { new byte[16], Enumerable.Range(0,16).Select(i => (byte)i).ToArray(),
            Enumerable.Repeat((byte)255,16).ToArray() })
        foreach (long limit in new[] { long.MinValue,-1,0,1,max-1,max,max+1,long.MaxValue })
        {
            int visits = 0;
            var options = new IterationOptions(observe: e => { if (e.Phase == IterationPhase.Visit) visits++; });
            var leaf = result.Single(l => l.Domain.Low <= limit && limit <= l.Domain.High);
            try
            {
                var value = (long)checkedRunner.RunChecked([pattern,limit],default,options);
                Check(leaf.Rejection == null && (value >>> 30) <= limit);
            }
            catch (ContractException) { Check(leaf.Rejection != null); }
            Check(visits == leaf.Visits);
        }
        Check(Analyze(model,entry,15) is [{ Rejection: entry, Visits: 0 }]);
        Check(Analyze(model,entry,16,50).IsDefault);
        Check(Analyze(Build(text.Replace("guid, 8","guid, 9")),entry,16).IsDefault);
        Check(Analyze(Build(text.Replace("limit + 1","limit + 0")),entry,16).IsDefault);
        Check(Analyze(Build(text.Replace("<< 34","<< 32")),entry,16)[1].Domain.High == (1L << 32)-1);
        Console.WriteLine($"PASS FromGuid length 16, inferred 0..{max}, 16 reads, both private contract witnesses");
    }
}
