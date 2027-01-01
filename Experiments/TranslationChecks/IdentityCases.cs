// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace TranslationChecks;

// Make candidates directly on verified plans. These edits deliberately bypass
// proof admission so the validator has to establish both premises itself.
internal static class IdentityCases
{
    private const string Shelf = """
        namespace Shelf;
        private const int[] Codes=Append(Append(Append(Append(int[](),0),1),2),3);
        private const int[] Slots=Append(Append(Append(Append(int[](),2),-1),3),0);
        private int Fetch(int row){return if(row<0){1/0}else{Codes[row]};}
        public int Lookup(int n){return Fetch(Slots[n]);}
        public int Other(int n){return Fetch(n);}
        public int Expose(int n){return Codes[n];}
        """;

    private static EntryPackage Build(string board, bool host = false, params string[] more)
    {
        List<SourceText> files = [new(board,"Shelf.gv")];
        List<string> entries = ["Shelf.Lookup", .. more];
        if (host)
        {
            files.Add(new("namespace External; ordered store int Save(int n);public int Log(int x){return Save(x);}",
                "External.gv"));
            entries.Add("External.Log");
        }
        return new GivePackage([.. files], entries: [.. entries]).Model;
    }

    private static EntryPackage Edit(EntryPackage m, string method, Func<Activity, Activity> change)
    {
        var d = m.Definitions.Single(item => item.Name == method);
        var revised = new NamedPlan(method, Plan.Create([.. d.Plan.Steps.Select(s => change(s.Activity))], d.Plan.Result));
        var candidate = new EntryPackage(m.Definitions.Replace(d, revised), m.Exports);
        if (candidate.Write().SequenceEqual(m.Write())) throw new Exception("ineffective edit " + method);
        return EntryPackage.Read(candidate.Write());
    }

    private static EntryPackage Copy(EntryPackage m) => Edit(m, "Shelf.Fetch", a => a.Name == "ColumnGet.int"
        ? a with { Name = "Copy", Inputs = [a.Inputs[1]] } : a);

    private static EntryPackage Set(EntryPackage m, string column, int row, int value) =>
        Edit(m, column, a => a.Bytes is { } data ?
            a with { Bytes = new(OwnedColumn.Set("int", data.ToArray(), row, value)) } : a);

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        Report Check(string label, EntryPackage before, EntryPackage after, Verdict expected, int limit = 2 << 20, bool read = true, int fuel = 65536)
        {
            var a = before.Write();
            var b = after.Write();
            var r = Validation.Check(a, b, fuel: fuel, literalBytes: limit);
            emit(label, a, b, r);
            if (r.Verdict != expected || r.Reason.Contains("contradicted", StringComparison.Ordinal) ||
                (expected == Verdict.Proved && read) != (r.IdentityReads != null))
                throw new Exception($"Unexpected identity verdict for {label} {r}");
            return r;
        }

        var model = Build(Shelf);
        var copy = Copy(model);
        var plain = Check("ordinal", model, copy, Verdict.Proved);
        if (plain.IdentityReads is not [{ Count: 4, Low: 0, High: 3 }]) throw new Exception("missing row bounds");
        Check("ordinal-budget", model, copy, Verdict.Unknown, 128);

        // Row one is never selected. The theorem still requires every cell.
        Check("ordinal-unseen", Set(model, "Shelf.Codes", 1, 51), copy, Verdict.Unknown);
        Check("ordinal-changed", Set(model, "Shelf.Codes", 2, 42), copy, Verdict.Counterexample);
        var redirected = Set(model, "Shelf.Slots", 0, 3);
        Check("ordinal-redirect", redirected, Copy(redirected), Verdict.Proved);
        Check("ordinal-stale", redirected, copy, Verdict.Counterexample);
        var oversized = Set(model, "Shelf.Slots", 0, 4);
        if (Check("ordinal-bounds", oversized, Copy(oversized), Verdict.Counterexample).Witness?.Before.Outcome != "Bounds")
            throw new Exception("erased bounds failure");
        var empty = Edit(model, "Shelf.Codes", a => a.Bytes != null
            ? a with { Bytes = new(OwnedColumn.Empty("int")) } : a);
        Check("ordinal-empty", empty, Copy(empty), Verdict.Counterexample);
        var bad = Edit(model, "Shelf.Codes", a => a.Bytes is { } data
            ? a with { Bytes = new([.. data.ToArray(), 0]) } : a);
        Check("ordinal-invalid", bad, Copy(bad), Verdict.Counterexample);

        var loop = Build(Shelf + """
            public int Loop(int n){
                var total=0;
                for(var i=0;i<n;i++){total=total+Fetch(i);}
                return total;
            }
            """, false, "Shelf.Loop");
        Check("ordinal-loop-caller", loop, Copy(loop), Verdict.Counterexample);
        var validated = Build(Shelf.Replace("Fetch(Slots[n])", "Require(n>0,Fetch(Slots[n]))"));
        Check("ordinal-validator", validated, Copy(validated), Verdict.Proved);
        Check("ordinal-lost-validator", validated, copy, Verdict.Counterexample);
        var swapped = Build(Shelf.Replace("1/0", "2147483647+1"));
        Check("ordinal-fault-swap", model, Copy(swapped), Verdict.Counterexample);

        var all = Build(Shelf, false, "Shelf.Other");
        Check("ordinal-extra-caller", all, Copy(all), Verdict.Counterexample);
        var expose = Build(Shelf, false, "Shelf.Expose");
        Check("ordinal-extra-use", expose, Copy(expose), Verdict.Proved);
        var protectedRoot = Build(Shelf, true);
        var kept = Copy(protectedRoot);
        Check("ordinal-protected", protectedRoot, kept, Verdict.Proved);
        var wrong = Edit(kept, "External.Log", a => a.Resource == "store" ? a with { Resource = "other" } : a);
        if (Check("ordinal-grant", protectedRoot, wrong, Verdict.Unknown).DifferentialPairs != 0)
            throw new Exception("unexpected provider replay");

        // Compile both sides independently, without consulting a proof library.
        const string exits = "if(n<0){return -1;} if(n>2){return -1;}";
        const string either = "if(n<0 || n>2){return -1;}";
        static EntryPackage Atlas(string body, string rows = "0,1,2", string extra = "")
        {
            string array = rows.Split(',').Aggregate("int[]()", (a, cell) => $"Append({a},{cell})");
            string source = $"namespace Atlas; private const int[] Ranks={array}; {extra} public int Place(int n){{{body}}}";
            return new GivePackage([new(source, "Atlas.gv")], entries: ["Atlas.Place"]).Model;
        }
        static EntryPackage Read(string guard, string rows = "0,1,2") => Atlas(guard + "return Ranks[n];", rows);
        static EntryPackage Direct(EntryPackage m) => Edit(m, "Atlas.Place", a => a.Name == "ColumnGet.int"
            ? a with { Name = "Copy", Inputs = [a.Inputs[1]] } : a);
        void Bounds(string label, string guard, Verdict verdict)
        {
            var source = Read(guard);
            var r = Check(label, source, Direct(source), verdict);
            if (verdict == Verdict.Proved && r.IdentityReads is not [{ Count: 3, Low: 0, High: 2 }])
                throw new Exception("missing bounds");
        }

        Bounds("two-exits", exits, Verdict.Proved);
        Bounds("short-circuit", either, Verdict.Proved);
        Bounds("changed-test", either.Replace("n>2", "n+0>2"), Verdict.Unknown);
        Bounds("wide-bound", exits.Replace("n>2", "n>3"), Verdict.Counterexample);
        Bounds("wrong-connective", either.Replace("||", "&&"), Verdict.Counterexample);

        const string guarded = "return if(n>=0 && n<Count(Ranks)){Ranks[n]}else{-1};";
        var quote = Atlas(guarded);
        var result = Direct(quote);
        Check("guarded-count", quote, result, Verdict.Proved);
        if (Check("count-byte-budget", quote, result, Verdict.Unknown, 448).Reason != "literal budget")
            throw new Exception("missing comparison debit");
        Check("count-graph-budget", quote, result, Verdict.Unknown, fuel: 32);
        Check("count-changed-guard", quote, Direct(Atlas(guarded.Replace("n>=0", "n>0"))), Verdict.Counterexample);
        var wide = Atlas(guarded.Replace("n<Count", "n<=Count"));
        Check("count-wide", wide, Direct(wide), Verdict.Counterexample);
        var ambiguous = Atlas(guarded.Replace("n>=0 && n<Count(Ranks)", "if(n>=0){n<Count(Ranks)}else{n>=0}"));
        Check("count-distinct-test", ambiguous, Direct(ambiguous), Verdict.Unknown);
        var dynamicCount = Atlas(guarded.Replace("Count(Ranks)", "Count(ReplaceAt(Ranks,0,n))"));
        Check("count-dynamic", dynamicCount, Direct(dynamicCount), Verdict.Unknown);
        var distinct = Atlas(guarded.Replace("Count(Ranks)", "Count(Other)"), extra:
            "private const int[] Other=Append(Append(Append(int[](),3),2),1);");
        Check("count-other", distinct, Direct(distinct), Verdict.Unknown);

        foreach (bool truncate in new[] { true, false })
        {
            var malformed = Edit(quote, "Atlas.Ranks", a =>
            {
                if (a.Bytes is not { } literal) return a;
                var bytes = literal.ToArray();
                if (truncate) bytes = bytes[..^1]; else bytes[0] ^= 1;
                return a with { Bytes = new(bytes) };
            });
            Check(truncate ? "count-short" : "count-header", malformed, Direct(malformed), Verdict.Unknown);
        }

        var validatedQuote = Atlas("var row=Require(n!=2,n); return if(row>=0 && row<Count(Ranks)){Ranks[row]}else{-1};");
        Check("count-validated", validatedQuote, Direct(validatedQuote), Verdict.Proved);
        Check("count-lost-validator", validatedQuote, result, Verdict.Counterexample);
        var differentCell = Edit(validatedQuote, "Atlas.Place", a => a.Name == "ColumnGet.int"
            ? a with { Name = "Copy", Inputs = [1] } : a);
        Check("count-different-cell", validatedQuote, differentCell, Verdict.Unknown);
        var fork = Atlas(guarded.Replace("-1", "1/0"));
        Check("count-fallback", fork, Direct(fork), Verdict.Proved);
        var otherFault = Atlas(guarded.Replace("-1", "2147483647+1"));
        var swap = Check("count-fork", fork, Direct(otherFault), Verdict.Counterexample);
        if (swap.Witness is not { Before.Outcome: "DivisionByZero", After.Outcome: "Overflow" })
            throw new Exception("lost fallback fault order");

        const string shared = """
            private int Get(int[] limits,int i){
                return if(i>=0 && i<Count(limits)){Ranks[i]}else{-1};
            }
            """;
        static EntryPackage Drop(EntryPackage m) => Edit(m, "Atlas.Get", a => a.Name == "ColumnGet.int"
            ? a with { Name = "Copy", Inputs = [a.Inputs[1]] } : a);
        var one = Atlas("return Get(Ranks,n);", extra: shared);
        Check("count-caller", one, Drop(one), Verdict.Proved);
        var hidden = Atlas("return if(n==3){Get(Append(Ranks,0),n)}else{Get(Ranks,n)};", extra: shared);
        if (Check("count-hidden", hidden, Drop(hidden), Verdict.Counterexample).Witness?.Before.Outcome != "Bounds")
            throw new Exception("missed alternate caller");

        Report Rows(string label, string rows, string rhs, Verdict verdict) =>
            Check(label, Read(either, rows), Atlas(either + "return " + rhs + ";"), verdict);
        Rows("double", "0,2,4", "n+n", Verdict.Proved);
        Rows("shifted", "7,8,9", "n+7", Verdict.Proved);
        Rows("polynomial", "-7,0,9", "(n+7)*(n-1)", Verdict.Proved);
        Rows("wrong-arithmetic", "0,2,4", "n*n", Verdict.Counterexample);
        Rows("wrong-use", "0,2,4", "n+(if(n==2){n/0}else{n})", Verdict.Counterexample);
        Rows("dormant-use", "0,2,4", "n+(if(n==9){n/0}else{n})", Verdict.Unknown);
        if (Rows("rhs-overflow", "0,1,2", "(n+2147483647)-2147483647", Verdict.Counterexample)
            .Witness?.After.Outcome != "Overflow") throw new Exception("lost intermediate overflow");

        string firstOnly = either.Replace("n>2", "n>0");
        Check("unreached-overflow", Read(firstOnly), Atlas(firstOnly + "return (n+2147483647)-2147483647;"),
            Verdict.Unknown);

        Report Arithmetic(string label, string expression, int keep, Verdict verdict)
        {
            var source = Atlas("return " + expression + ";");
            var candidate = Edit(source, "Atlas.Place", a => a.Name is "Add" or "Sub" or "Mul"
                ? a with { Name = "Copy", Inputs = [a.Inputs[keep]] } : a);
            return Check(label, source, candidate, verdict, read: false);
        }
        Arithmetic("plus-zero", "n+0", 0, Verdict.Proved);
        Arithmetic("zero-plus", "0+(18/n)", 1, Verdict.Proved);
        Arithmetic("guarded-sum", "if(n<1){42}else{0+(18/n)}", 1, Verdict.Proved);
        Arithmetic("one-times", "1*n", 1, Verdict.Proved);
        Arithmetic("minus-zero", "n-0", 0, Verdict.Proved);
        Arithmetic("zero-minus", "0-n", 1, Verdict.Counterexample);
        Arithmetic("wrong-sum", "n+1", 0, Verdict.Counterexample);
        Arithmetic("dormant-sum", "n+(if(n==12345){1}else{0})", 0, Verdict.Unknown);
        if (Arithmetic("lost-divide", "0+(0/n)", 0, Verdict.Counterexample).Witness?.Before.Outcome != "DivisionByZero")
            throw new Exception("lost operand failure");
    }
}
