// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.Computation.Frozen;

namespace TranslationChecks;

internal static class Cases
{
    private const string Reader = """
        namespace Lab;
        private record Scale { int[] marks; int[] drift; int[] archive; int origin; }
        private const Scale Fixed=Scale(Append(Append(int[](),50),51), Append(int[](),33), Append(int[](),999),10);
        private const Scale Irregular=Scale(int[](), Append(Append(int[](),71),72), Append(int[](),998),20);
        private int Scan(Scale s,int k){
            var total=0;
            for(var i=0;i<Count(s.drift);i++){
                if(i<k){total=total+s.drift[i];}
            }
            return total;
        }
        private int Read(Scale s,int k){
            if(Count(s.marks)>0){
                if(k<s.origin){return -1;}
                return s.marks[k-s.origin];
            }
            return Scan(s,k);
        }
        public int Direct(int k){return Read(Fixed,k);}
        public int Total(int k){return Read(Irregular,k);}
        public int Hidden(int k){
            if(k<0){return Read(Irregular,0-k);}
            return Read(Fixed,k);
        }
        """;

    private const string Steps = """
        namespace Probe;
        private int Read(int x){if(x==0){return 1;} return 9;}
        public int Main(int n){
            var v=Read(0);
            for(var i=0;i<n;i++){v=v+Read(i);}
            return v;
        }
        private int Rate(int x){if(x==0){return 3;} return 10/(1-x);}
        private int Forward(int x){return Rate(x);}
        public int Charge(int n){
            var v=Rate(0);
            for(var i=0;i<n;i++){v=v+Forward(i);}
            return v;
        }
        """;

    private static byte[] Compile(string source, params string[] roots) =>
        new GivePackage([new(source, "Case.gv")], entries: [.. roots]).Model.Write();
    private static byte[] Optimized(byte[] original) => GiveSpecialization.Apply(EntryPackage.Read(original)).Write();

    // Change a typed retained payload while keeping its declaration and byte extent.
    private static byte[] BreakTag(EntryPackage model, int first)
    {
        int count = 0;
        Activity Edit(Activity a)
        {
            if (a.Bytes is not { } data || !OwnedColumn.Get("int", data.ToArray(), 0).Equals(first)) return a;
            count++;
            var copy = data.ToArray();
            copy[0] ^= 1;
            return a with { Bytes = new(copy) };
        }
        var changed = new EntryPackage([.. model.Definitions.Select(d => new NamedPlan(d.Name,
            Plan.Create([.. d.Plan.Steps.Select(s => Edit(s.Activity))], d.Plan.Result)))], model.Exports);
        if (count != 1) throw new Exception("missing unique tag target");
        return changed.Write();
    }

    internal static void Run(Action<string, byte[], byte[], Report> emit)
    {
        Report Test(string name, byte[] before, byte[] after, Verdict expected, int fuel = 65536, int bytes = 2 << 20, int first = 3)
        {
            var report = Validation.Check(before, after, fuel, bytes, first);
            emit(name, before, after, report);
            if (report.Verdict != expected || report.Reason.StartsWith("graph proof contradicted", StringComparison.Ordinal) ||
                (expected == Verdict.Counterexample) != (report.Witness != null))
                throw new Exception($"Expected {expected} for {name}, got {report}");
            return report;
        }

        void Optimize(string name, byte[] before, bool requireRewrite = false)
        {
            var after = Optimized(before);
            if (requireRewrite && before.SequenceEqual(after)) throw new Exception(name + " was unchanged");
            Test(name, before, after, Verdict.Proved);
        }

        var direct = Compile(Reader, "Lab.Direct");
        var sparse = Compile(Reader, "Lab.Total");
        Optimize("direct", direct, true);
        Optimize("sparse", sparse, true);
        Optimize("mixed", Compile(Reader, "Lab.Direct", "Lab.Total", "Lab.Hidden"));
        Optimize("hidden", Compile(Reader, "Lab.Hidden"));
        Test("wrong-hidden-caller", Compile(Reader, "Lab.Hidden"),
            Compile(Reader.Replace("Read(Irregular,0-k)", "Read(Fixed,0-k)"), "Lab.Hidden"), Verdict.Counterexample);
        var old = EntryPackage.Read(direct);
        var reduced = EntryPackage.Read(Optimized(direct));
        if (old.ConstantBytes <= reduced.ConstantBytes || old.Definitions.Length <= reduced.Definitions.Length ||
            reduced.Definitions.SelectMany(d => d.Plan.Steps).Any(s => Iteration.StepName(s.Activity.Name) != null))
            throw new Exception("expected physical removal of unused payloads and cold loop");
        var damaged = BreakTag(old, 50);
        var bad = Test("damaged", direct, damaged, Verdict.Counterexample);
        if (bad.Witness?.After.Outcome != "InvalidValue") throw new Exception("unchecked malformed column");
        Test("dormant", direct, BreakTag(old, 999), Verdict.Proved);
        Optimize("damaged-specialization", damaged);
        Test("logical-limit", direct, reduced.Write(), Verdict.Unknown, fuel: 1);
        Test("literal-limit", direct, reduced.Write(), Verdict.Unknown, bytes: 1);
        Test("wrong-value", direct, Compile(Reader.Replace("(),50", "(),57"), "Lab.Direct"), Verdict.Counterexample);
        Test("dropped-root", Compile(Reader, "Lab.Direct", "Lab.Total"), direct, Verdict.Unknown);

        var main = Compile(Steps, "Probe.Main");
        var charge = Compile(Steps, "Probe.Charge");
        Optimize("main", main);
        Optimize("charge", charge);
        var badMain = Test("missed-loop-caller", main, Compile(Steps.Replace("Read(i)", "Read(0)"), "Probe.Main"),
            Verdict.Counterexample);
        if (badMain.Witness is not { Input: 3, Before.Outcome: "value 20", After.Outcome: "value 4" })
            throw new Exception("Main(3) regression");
        var badStep = Test("missed-transitive-caller", charge,
            Compile(Steps.Replace("Forward(i)", "Forward(0)"), "Probe.Charge"), Verdict.Counterexample, first: 2);
        if (badStep.Witness is not { Input: 2, Before.Outcome: "DivisionByZero", After.Outcome: "value 9" })
            throw new Exception("Charge(2) regression");

        // The presence of a real guard inside a step must keep an open
        // index symbolic, even when the initial state equals zero.
        const string stepChoice = """
            namespace Branch;
            public int Run(int n){
                var v=0;
                for(var i=0;i<n;i++){
                    if(i==0){v=v+1;}else{v=v+9;}
                }
                return v;
            }
            """;
        Test("wrong-step", Compile(stepChoice,"Branch.Run"),
            Compile(stepChoice.Replace("v+9","v+7"),"Branch.Run"), Verdict.Counterexample);

        const string guard = """
            namespace Guard;
            private record Key { int mode; int ticket; requires Valid; }
            private bool Valid(int mode,int ticket){return ticket>0;}
            private int Pick(Key a,int spare){if(a.mode==1){return 12;}return spare;}
            public int Run(int x){return Pick(Key(1,x),1/(x-3));}
            """;
        var valid = Compile(guard, "Guard.Run");
        Optimize("validator", valid);
        Test("lost-validator", valid, Compile(guard.Replace("ticket>0","ticket>=0"), "Guard.Run"), Verdict.Counterexample);
        Test("forced-spare", valid, Compile(guard.Replace("Key(1,x)", "Key(2,x)"), "Guard.Run"), Verdict.Counterexample);

        const string share = """
            namespace Alias;
            private int Walk(int n){var v=0;for(var i=0;i<n;i++){v=v+1;}return v;}
            public int Run(int n){var x=Walk(n);return x+x;}
            """;
        var alias = Test("duplicate-loop", Compile(share,"Alias.Run"),
            Compile(share.Replace("x+x", "x+Walk(n)"),"Alias.Run"), Verdict.Counterexample);
        if (alias.Witness is not { } w || w.Before.Outcome != w.After.Outcome ||
            w.Before.Trace.Length == w.After.Trace.Length) throw new Exception("missed changed visits");

        const string display = """
            namespace Board;
            private record Readings { int[] codes; int[] unused; int[] amounts; }
            private const Readings Panel=Readings(Append(int[](),7),Append(int[](),55),Append(int[](),91));
            private string Render(Readings p){
                var text="";
                for(var i=0;i<Count(p.codes);i++){
                    var code=p.codes[i];
                    var amount=p.amounts[i];
                    text=$"{text}[{code}={amount}]";
                }
                return text;
            }
            public string Rows(){return Render(Panel);}
            """;
        var panel = Compile(display, "Board.Rows");
        Optimize("capture", panel, true);
        var smaller = EntryPackage.Read(Optimized(panel));
        int swaps = 0;
        Activity Swap(Activity a)
        {
            if (Iteration.StepName(a.Name) == null) return a;
            if (a.Inputs.Length != 4) throw new Exception("expected just two retained captures");
            swaps++;
            return a with { Inputs = [a.Inputs[0], a.Inputs[1], a.Inputs[3], a.Inputs[2]] };
        }
        var swapped = new EntryPackage([.. smaller.Definitions.Select(d => new NamedPlan(d.Name,
            Plan.Create([.. d.Plan.Steps.Select(s => Swap(s.Activity))], d.Plan.Result)))], smaller.Exports);
        if (swaps != 1 || Test("capture-swap", panel, swapped.Write(), Verdict.Counterexample).Witness is not
            { Before.Outcome: "value [7=91]", After.Outcome: "value [91=7]" })
            throw new Exception("wrong capture binding");

        const string host = """
            namespace Effects;
            read int Sensor(int x);
            ordered journal int Stamp(int x);
            public int Run(int n){var x=Stamp(n);return Sensor(n);}
            """;
        var effects = Compile(host, "Effects.Run");
        Optimize("effects", effects);
        var grants = Test("changed-grant", effects, Compile(host.Replace("Sensor","Spare"),"Effects.Run"), Verdict.Unknown);
        if (grants.DifferentialPairs != 0) throw new Exception("unexpected host replay");

        MixedCases.Run(emit);
        RouteCases.Run(emit);
        FoldCases.Run(emit);
        LongFoldCases.Run(emit);
        IdentityCases.Run(emit);

        const string code = "namespace Controls; public int Run(int x){return ";
        byte[] Body(string expr) => Compile(code + expr + ";}", "Controls.Run");
        Test("fault-order", Body("1/x + (2147483647+(x+1))"), Body("(2147483647+(x+1)) + 1/x"), Verdict.Counterexample);
        Test("algebra-only", Body("x"), Body("x+0"), Verdict.Unknown);
        Test("rare-input", Body("x"), Body("if(x==12345){0}else{x}"), Verdict.Unknown);
    }
}
