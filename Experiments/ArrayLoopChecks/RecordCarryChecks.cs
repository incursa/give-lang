// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class RecordCarryChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        void Expect(string label, string signature, string body, params (int Input, object Result, int Visits)[] cases)
        {
            var source = new SourceText("namespace Carry;\n" + body, "Carry.gv");
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(source));
            if (analysis.Scalar is not { } scalar)
                throw new Exception(label + "\n" + string.Join("\n", analysis.Diagnostics));
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            Check(plan.Write() == scalar.Write(), label + " scalar round trip");
            var bytes = new GivePackage([source]).Model.Write();
            var package = EntryPackage.Read(bytes);
            Check(bytes.SequenceEqual(package.Write()), label + " package round trip");
            var runner = new EntryRunner(package.Link(["Carry.main"], [])["Carry.main"],
                (_, _) => throw new Exception("Unexpected host request"));

            // Inspect both private step signatures. A strict int seed and a
            // one-field product must stay distinct after serialization.
            // State and index come first, followed by the live captures.
            void Shape(IEnumerable<Plan> bodies)
            {
                var step = bodies.Single(p => p.Steps[p.Result - 1].Activity.Name is "IterationResult" or "BlockResult");
                string actual = string.Join(",", step.Steps.TakeWhile(s => s.Activity.Form == Form.Argument)
                    .Select(s => s.Activity.Type));
                Check(actual == signature, $"{label} expected ({signature}), got ({actual})");
            }
            Shape(plan.Functions.Values);
            Shape(package.Definitions.Select(d => d.Plan));

            foreach (var (input, expected, visits) in cases)
            {
                Probe("scalar checked", o => ScalarRunner.RunChecked(plan, input, default, o));
                Probe("scalar guided", o => ScalarRunner.Run(plan, input, default, o));
                Probe("retained checked", o => runner.RunChecked([input], default, o));
                Probe("retained guided", o => runner.Run([input], default, o));

                void Probe(string mode, Func<IterationOptions, object> run)
                {
                    int count = 0;
                    var options = new IterationOptions(16, e => { if (e.Phase == IterationPhase.Visit) count++; });
                    object actual;
                    try { actual = run(options); }
                    catch (Exception e) when (ScalarRunner.Classify(e) != null) { actual = e.GetType(); }
                    Check(actual.Equals(expected) && count == visits,
                        $"{label} {mode}({input}) expected {expected} in {visits} visits, got {actual} in {count}");
                }
            }
        }

        const string cell = """
            private record Cell { int value; requires Positive; }
            private bool Positive(int value) { return value > 0; }

            """;
        const string nested = cell + """
            private record Wrap { Cell inner; requires Small; }
            private bool Small(Cell inner) { return inner.value <= 9; }

            """;
        var contract = typeof(ContractException);
        var divide = typeof(DivideByZeroException);
        var overflow = typeof(OverflowException);

        // A demanded primitive loop forces its seed even if the first
        // assignment ignores it. The same arithmetic inside Cell is lazy.
        Expect("strict primitive", "int,int", """
            public int main(int n) {
                var x = 1 / 0;
                for (var i=0; i<n; i++) { x = i+1; }
                return x;
            }
            """, (0, divide, 0), (2, divide, 0));
        Expect("overwritten field", "locals.int,int", cell + """
            public int main(int n) {
                var x = Cell(1 / 0);
                for (var i=0; i<n; i++) { x = Cell(i+1); }
                return x.value;
            }
            """, (-1, divide, 0), (0, divide, 0), (1, 1, 1), (3, 3, 3));
        Expect("nested gates", "locals.int,int", nested + """
            public int main(int n) {
                var x = Wrap(Cell(0));
                for (var i=0; i<n; i++) { x = Wrap(Cell(i)); }
                return x.inner.value;
            }
            """, (0, contract, 0), (1, contract, 1), (2, 1, 2), (10, 9, 10), (11, contract, 11));
        Expect("prior version", "locals.int,int,int", nested + """
            public int main(int n) {
                var x = Wrap(Cell(n));
                var original = x;
                for (var i=0; i<2; i++) { x = Wrap(Cell(x.inner.value + original.inner.value)); }
                return x.inner.value;
            }
            """, (0, contract, 2), (1, 3, 2), (3, 9, 2), (4, contract, 2), (10, contract, 2));
        // Only n and the selected leaf cross the step boundary. The original
        // Source gate still rejects n=1 without touching the spare field.
        Expect("captured projection", "locals.int,int,int,int", cell + """
            private record Source { Cell selected; int limit; int spare; requires Allowed; }
            private bool Allowed(Cell selected,int limit,int spare) { return limit > 0; }
            public int main(int n) {
                var source = Source(Cell(n), n-1, 1/0);
                var x = Cell(7);
                for (var i=0; i<3; i++) {
                    if (i>=n) { continue; }
                    x = Cell(x.value+source.selected.value);
                }
                return x.value;
            }
            """, (0, 7, 3), (1, contract, 3), (2, 11, 3), (3, 16, 3));
        Expect("signed replacement", "locals.int,int", """
            private record Box { int value; }
            public int main(int n) {
                var x = Box(-2147483648);
                for (var i=0; i<n; i++) {
                    x = if (i==0) {Box(0-x.value)} else {Box(-i)};
                }
                return x.value;
            }
            """, (0, int.MinValue, 0), (1, overflow, 1), (2, -1, 2), (4, -3, 4));
        Expect("early return", "locals.int.bool.int,int,int", nested + """
            private Wrap StopAt(int n) {
                var x = Wrap(Cell(0));
                for (var i=0; i<4; i++) {
                    if (i==n) { return x; }
                    x = Wrap(Cell(i+1));
                }
                return Wrap(Cell(1/0));
            }
            public int main(int n) { return StopAt(n).inner.value; }
            """, (0, contract, 1), (1, 1, 2), (3, 3, 4), (4, divide, 4));
        // The field used by a break condition is demanded before an
        // independent replacement. A failed gate must stop the first visit.
        Expect("condition demand", "locals.int,int", cell + """
            public int main(int n) {
                var x = Cell(n);
                for (var i=0; i<3; i++) {
                    if (x.value==2) { break; }
                    x = Cell(i+2);
                }
                return x.value;
            }
            """, (0, contract, 1), (1, 2, 2), (2, 2, 1));
        Expect("hidden arithmetic", "locals.int,int", """
            private record Rejected { int value; requires Denied; }
            private bool Denied(int value) { return false; }
            public int main(int n) {
                var x = Rejected(1/0);
                for (var i=0; i<n; i++) { x = Rejected(1/0); }
                return if (n<0) { 17 } else { x.value };
            }
            """, (-1, 17, 0), (0, contract, 0), (2, contract, 2));
        Expect("overwritten text", "locals.text,int", """
            private record Word { string value; requires Nonempty; }
            private bool Nonempty(string value) { return Length(value) > 0; }
            public int main(int n) {
                var x = Word("");
                for (var i=0; i<n; i++) {
                    x = if (i==0) { Word("a") } else { Word(x.value+"b") };
                }
                return Length(x.value);
            }
            """, (0, contract, 0), (1, 1, 1), (3, 3, 3));

        // Enumerate all three-visit histories. Read the final dependency
        // chain backwards until a replacement cuts off the older producer.
        static object LastValue(int path)
        {
            int added = 0;
            for (int i = 2; i >= 0; i--)
                switch ((path >> (2 * i)) & 3)
                {
                    case 1: return typeof(ContractException);
                    case 2: return i + 1 + added;
                    case 3: added += 3; break;
                }
            return typeof(DivideByZeroException);
        }
        Expect("replacement history", "locals.int,int,int", cell + """
            public int main(int n) {
                var x = Cell(1/0);
                for (var i=0; i<3; i++) {
                    var action = (n >> (2*i)) & 3;
                    if (action==0) { continue; }
                    if (action==1) { x = Cell(0); continue; }
                    if (action==2) { x = Cell(i+1); continue; }
                    x = Cell(x.value+3);
                }
                return x.value;
            }
            """, Enumerable.Range(0, 64).Select(n => (n, LastValue(n), 3)).ToArray());
        return checks;
    }
}
