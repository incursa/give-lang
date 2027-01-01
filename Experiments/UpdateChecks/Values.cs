// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class Values
{
    public static int Run()
    {
        const string entry = "Changes.main";
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            checks++;
        }

        void Cases(string name, string source, params (int Input, object Expected)[] cases)
        {
            var file = new SourceText(source, name + ".gv");
            var bytes = new GivePackage([file]).Model.Write();
            var model = EntryPackage.Read(bytes);
            Check(model.Write().SequenceEqual(bytes), name + " failed model round trip");
            Check(model.Exports is [entry] && model.Analyze(entry).Requirements.IsEmpty,
                name + " exposed a helper or host requirement");
            var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Host call"));
            // The same single-entry examples are legal without namespace or visibility markers.
            var plain = source.Replace("namespace Changes;", "", StringComparison.Ordinal)
                .Replace("private ", "", StringComparison.Ordinal).Replace("public ", "", StringComparison.Ordinal);
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(plain, file.Path)));
            if (analysis.Scalar is not { } plan)
                throw new Exception(name + " headerless: " + string.Join("\n", analysis.Diagnostics));
            var scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(plan.Write()));
            Check(scalar.Write() == plan.Write(), name + " failed scalar round trip");
            foreach (var (input, expected) in cases)
            {
                void Observe(string mode, Func<object> execute)
                {
                    object actual;
                    try { actual = execute(); }
                    catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } failure)
                    { actual = failure; }
                    Check(actual.Equals(expected), $"{name}({input}) {mode} expected {expected}, got {actual}");
                }
                Observe("checked entry", () => runner.RunChecked([input]));
                Observe("prepared entry", () => runner.Run([input]));
                Observe("checked scalar", () => ScalarRunner.RunChecked(scalar, input));
                Observe("prepared scalar", () => ScalarRunner.Run(scalar, input));
            }
        }

        var counter = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Counter.gv"));
        Cases("Counter", counter, (2, "4/7/7/9/7"), (-5, "4/7/7/2/0"),
            (int.MaxValue, ScalarFailure.Overflow), (0, "4/7/7/7/5"));

        // The second assignment still reads the ordinary argument as it was at the call.
        const string snapshots = """
            namespace Changes;
            private record Counter {
                int x;
                mut operation void Blend(Counter prior) {
                    self = Counter(self.x + 1);
                    self = Counter(self.x + prior.x);
                }
                operation void CopyTo(mut Counter target) {
                    target = Counter(0);
                    target = Counter(self.x + 5);
                }
            }
            public string main(int n) {
                var c = Counter(n);
                var alias = c;
                var captured = () => c.x;
                mut c.Blend(c);
                var middle = c;
                c.CopyTo(mut c);
                var other = Counter(0);
                alias.CopyTo(mut other);
                return $"{alias.x}/{captured()}/{middle.x}/{c.x}/{other.x}";
            }
            """;
        Cases("Snapshots", snapshots, (3, "3/3/7/12/8"), (-2, "-2/-2/-3/2/3"), (int.MaxValue, ScalarFailure.Overflow));

        const string scalar = """
            namespace Changes;
            private void Combine(int prior, mut int x) {
                x = x + 1;
                x = x + prior;
            }
            public int main(int n) {
                var a = n;
                Combine(a, mut a);
                return a;
            }
            """;
        Cases("Scalar", scalar, (8, 17), (-5, -9), (int.MaxValue, ScalarFailure.Overflow));

        Cases("Loop", """
            namespace Changes;
            private record Tally {
                int x;
                mut operation void Bump(int i) { self = Tally(self.x + i); }
            }
            public int main(int n) {
                var total = Tally(2);
                for (var i = 0; i < n; i++) {
                    if (i == 1) { continue; }
                    mut total.Bump(i);
                    if (i == 3) { break; }
                }
                return total.x;
            }
            """, (0, 2), (2, 2), (3, 4), (9, 7));

        const string arrays = """
            namespace Changes;
            private void Push(mut int[] values, int value) {
                values = Append(values, value);
            }
            private void Change(int i, mut int[] values) {
                values = ReplaceAt(values, i, 7);
            }
            private int[] Build(int n) {
                var items = int[]();
                for (var i = 0; i < n; i++) {
                    Push(mut items, i + 1);
                }
                return items;
            }
            private const int[] Saved = Build(3);
            public string main(int n) {
                var a = Saved;
                var before = a;
                Change(n, mut a);
                Push(mut a, a[0]);
                var live = Build(n);
                return $"{Saved[0]}/{before[0]}/{a[0]}/{a[1]}/{a[2]}/{a[^1]}/{Count(a)}/{Count(live)}";
            }
            """;
        Cases("Arrays", arrays, (0, "1/1/7/2/3/7/4/0"), (2, "1/1/1/2/7/1/4/2"),
            (3, ScalarFailure.Bounds), (1, "1/1/1/7/3/1/4/1"));

        const string validation = """
            namespace Changes;
            private record Rate { int cents; requires Legal; }
            private bool Legal(int cents) { return cents >= 0; }
            private record Offer { Rate rate; int days; requires Active; }
            private bool Active(Rate rate, int days) { return days > 0; }
            private void Revise(mut Offer target, int cents, int days) {
                target = Offer(Rate(cents), days);
            }
            private Offer Build(int n) {
                var current = Offer(Rate(5), 1);
                Revise(mut current, n, 10 - n);
                return current;
            }
            private const Offer Saved = Build(4);
            public int main(int n) {
                var local = Saved;
                Revise(mut local, n, 10 - n);
                return local.rate.cents * 2 + Build(n).days + Saved.rate.cents;
            }
            """;
        Cases("Validated", validation, (3, 17), (-1, ScalarFailure.Contract),
            (10, ScalarFailure.Contract), (0, 14));

        Cases("Dormant", """
            namespace Changes;
            private void Divide(mut int x, int denominator) { x = x / denominator; }
            private void Write(mut int x, int value) { x = value; }
            public int main(int n) {
                var a = 18;
                var old = a;
                Divide(mut a, 0);
                if (n == 0) { return old; }
                if (n == 1) { return a; }
                Write(mut a, 7);
                return a;
            }
            """, (0, 18), (1, ScalarFailure.DivisionByZero), (2, 7));

        Cases("Identifiers", """
            namespace Changes;
            public int main(int mut) {
                var void = mut + 1;
                return void;
            }
            """, (4, 5));

        void Reject(string text, string old, string change, params string[] reasons)
        {
            if (!text.Contains(old, StringComparison.Ordinal)) throw new Exception("Missing edit " + old);
            var source = new SourceText(text.Replace(old, change, StringComparison.Ordinal), "Invalid.gv");
            try { _ = new GivePackage([source]); }
            catch (InvalidDataException e) when (reasons.All(s => e.Message.Contains(s, StringComparison.Ordinal)))
            {
                checks++;
                return;
            }
            throw new Exception("Accepted invalid update " + change);
        }

        // Each mutation below changes a previously exercised program at one site.
        Reject(counter, "mut local.Bump(n);", "mut Saved.Bump(n);");
        Reject(counter, "mut local.Bump(n);", "local.Bump(n);", "GV2093", "mut on the receiver");
        Reject(counter, "Add(mut c, n);", "Add(c, n);", "GV2100", "mut before");
        Reject(counter, "AddTo(n, mut c);", "AddTo(n, c);", "GV2100", "mut before");
        Reject(snapshots, "alias.CopyTo(mut other);", "alias.CopyTo(other);", "GV2093", "mut on argument 1");
        Reject(counter, "mut local.Bump(n);", "Steps(n);", "GV2100");
        Reject(counter, "AddTo(n, mut c);", "AddTo(n, mut Counter(0));");
        Reject(counter, "AddTo(n, mut c);", "AddTo(mut n, mut c);", "GV2100");
        Reject(counter, "AddTo(n, mut c);", "var result = AddTo(n, mut c);");
        Reject(counter, "Add(mut c, n);", "Add(mut c, n); return c;", "GV2093");
        Reject(snapshots, "target = Counter(0);", "self = Counter(0);");
        Reject(snapshots, "mut c.Blend(c);", "mut c.Blend(mut c);", "GV2100");
        Reject(scalar, "private void Combine", "private void Clear(mut view data) { data = data; } private void Combine",
            "GV4002");
        Reject(scalar, "public int main(int n) {", """
            private void Clear(mut bytes data) { data = Byte(0); }
            public int main(int n) {
                var part = Slice(Byte(1), 0, 1);
                Clear(mut part);
            """, "MS5109");
        Reject(scalar, "Combine(a, mut a);", "Combine(a, mut n);");
        Reject(scalar, "Combine(a, mut a);", "for (var i=0; i<1; i++) { Combine(a, mut i); }");
        Reject(scalar, "Combine(a, mut a);",
            "var items = Append(int[](), n); Combine(a, mut items[0]);");
        Reject(arrays, "Change(n, mut a);", "Change(n, mut Saved);");
        Reject(arrays, "Push(mut items, i + 1);", "Push(mut items, 10 / (i - 1));", "GV2015", "DivisionByZero");
        Reject(validation, "Saved = Build(4);", "Saved = Build(-1);", "GV2015", "Contract");

        // A source-callable helper with an otherwise exportable scalar signature
        // must still be reached through the ordinary main entry.
        var exposed = new SourceText(scalar.Replace("private void Combine", "public void Combine",
            StringComparison.Ordinal), "Exposed.gv");
        Check(new GivePackage([exposed]).Model.Exports is [entry], "Writable helper leaked into service");
        try { _ = new GivePackage([exposed], entries: ["Changes.Combine"]); }
        catch (InvalidDataException e) when (e.Message.Contains("GV2093", StringComparison.Ordinal))
        {
            checks++;
            return checks;
        }
        throw new Exception("Selected writable service entry");
    }
}
