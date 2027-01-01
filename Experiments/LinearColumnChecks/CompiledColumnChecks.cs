// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class CompiledColumnChecks
{
    private const string Program = """
        namespace Warehouse;
        private record Item { int count; int cost; }
        private record Bin { Item item; int other; }
        private Item Read(int n) { return Item(7, 8/n); }

        public int Units(int n) { return Read(n).count; }
        public serial int Inspect(int n) { return Read(n).count; }
        public int One(int n) { return Recover(Read(n).count, 51); }
        public int Whole(int n) { return Recover(Read(n), Item(51, 9)).count; }
        public int Both(int n) {
            var current = Read(n);
            var first = Recover(current, Item(51, 9));
            return first.count + current.cost;
        }
        public int Notice(int n) {
            var result = Attempt(Bin(Read(n), 2147483647+n));
            return if (result.ok) { result.value.other } else { result.error };
        }
        public int Remainder(int n) { return n % (0-1); }
        public int Early(int n) {
            var total = 0;
            for (var i = 0; i < n; i++) {
                if (i == 1) { continue; }
                if (i == 4) { break; }
                total = total + i;
            }
            return total;
        }
        private int TallyBoxes(int n) {
            var total = 0;
            for (var i = 0; i < n; i++) { total = total + 2; }
            return total;
        }
        public int RecoverSum(int n) { return Recover(TallyBoxes(n), 66); }
        public int StrictPair(int n) { return Recover(1/(n-n) + TallyBoxes(n), 42); }
        public int LazyPair(int n) { return Recover(n, TallyBoxes(n)); }
        public int Symbols(int n) {
            var word = "𐐷A" + FormatInt(n);
            var words = Append(string[](), word);
            var letters = char[]();
            foreach (var symbol in words[0]) {
                letters = Append(letters, symbol);
            }
            var width = Length(words[0][0..2]);
            return if (words[0] == word && letters[1] == 'A') {
                (int)letters[0] + width + Count(letters)
            } else { 0 };
        }
        public int Digits(int n) {
            var words = string[]();
            for (var i = 0; i < 8; i++) { words = Append(words, $"part{i + 100}"); }
            var item = words[(n & 7) ^ 1];
            return ParseInt(item[4..]);
        }
        public int BitValue(int n) {
            var a = 9223372036854775811UL;
            var words = Append(ulong[](), a);
            return (int)words[0][n];
        }
        public int High(int n) {
            var words = Append(ulong[](), 18446744073709551615UL);
            var shifted = words[0] >>> 60;
            var result = ~shifted & 255UL;
            return (int)result + (int)words[0][^1];
        }
        public int ForcedOverflow(int n) {
            var first = 18446744073709551615UL;
            var next = first + (ulong)(n & 1);
            return (int)(next & 255UL);
        }
        public int Narrowed(int n) {
            var large = Widen(n) * 2L + 1L;
            var result = Append(long[](), large);
            return Narrow(result[0]);
        }
        public int Unsigned(int n) {
            var bits = (uint)(n & 255);
            var row = Append(uint[](), bits);
            return (int)(((row[0] | 1U) * 131071U) >>> 4);
        }
        public int Octets(int n) {
            var code = 0;
            foreach (var octet in Byte(n)) { code = code + octet; }
            return code;
        }
        public int Ignore(int n) { return if (n == 0) { 37 } else { TallyBoxes(n) }; }
        public int FromArray(int n) {
            var items = Append(int[](), n);
            var saved = items;
            for (var i = 0; i < 4; i++) { items = Append(items, i); }
            return Recover(saved[1], items[3]) + saved[0];
        }
        public int Columns(int n) {
            var rows = Append(Item[](), Item(n, 100/(n-n)));
            var count = 0;
            for (var i = 0; i < n; i++) { count = count + rows[0].count; }
            return count;
        }
        """;

    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("Compiled column check: " + message);
            checks++;
        }
        T Reject<T>(Action run) where T : Exception
        {
            try { run(); }
            catch (T e) { checks++; return e; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        static object Observe(Func<object> run)
        {
            try { return run(); }
            catch (Exception e) when (ScalarRunner.Classify(e) is { } why) { return why; }
        }
        static EntryPackage App(string body) => new GivePackage([new("namespace Test;" + body, "Test.gv")]).Model;
        static CompiledColumns Compile(EntryPackage package) => CompiledColumns.Compile(EntryPackage.Read(package.Write()));

        var all = new GivePackage([new(Program, "Warehouse.gv")]).Model;
        Reject<InvalidDataException>(() => Compile(all));
        Reject<InvalidDataException>(() => Compile(App("public int Run(string s){return Length(s);}")));
        Reject<InvalidDataException>(() => Compile(App("read int Quote(int n); public int Run(int n){return Quote(n);}")));
        Reject<InvalidDataException>(() => Compile(App("public bool Run(int n){return n<0;}")));
        var widened = Compile(App("public long Run(int n){return Widen(n);}"));
        Check(widened.RunIntegers([int.MinValue]) is long value && value == int.MinValue, "signed widening");
        Reject<InvalidOperationException>(() => widened.Run([1]));
        Reject<ArgumentException>(() => widened.RunIntegers([1L]));
        Reject<ArgumentException>(() => widened.RunIntegers([null!]));
        var add = Compile(App("public ulong Run(ulong n,byte b){return n+(ulong)b;}"));
        Check(add.RunIntegers([ulong.MaxValue - 255, (byte)255]) is ulong.MaxValue, "unsigned next");
        Reject<OverflowException>(() => add.RunIntegers([ulong.MaxValue, (byte)1]));
        Reject<ArgumentException>(() => add.RunIntegers([1UL, 1]));
        Reject<ArgumentException>(() => add.RunIntegers([1L, (byte)1]));
        foreach (var (type, first, last) in new (string, object, object)[]
        {
            ("sbyte", sbyte.MinValue, sbyte.MaxValue), ("byte", byte.MinValue, byte.MaxValue),
            ("short", short.MinValue, short.MaxValue), ("ushort", ushort.MinValue, ushort.MaxValue),
            ("int", int.MinValue, int.MaxValue), ("uint", uint.MinValue, uint.MaxValue),
            ("long", long.MinValue, long.MaxValue), ("ulong", ulong.MinValue, ulong.MaxValue)
        })
        {
            var identity = Compile(App($"public {type} Run({type} n){{var a=Append({type}[](),n);return a[0];}}"));
            Check(identity.RunIntegers([first]).Equals(first) && identity.RunIntegers([last]).Equals(last),
                "integer column " + type);
        }

        foreach (var name in all.Exports)
        {
            var selected = new EntryPackage(all.Definitions, [name]);
            var expected = name.Split('.')[1];
            foreach (var version in new[] { selected, GiveSpecialization.Apply(selected) })
            {
                var kernel = Compile(version);
                var runner = new EntryRunner(version.Link([name], [])[name], (_, _) => throw new Exception());
                int[] inputs = expected is "RecoverSum" or "Columns" or "Ignore" or "StrictPair" ? [-2, 0, 1, 2, 11] :
                    expected is "BitValue" or "Octets" ? [-2, 0, 1, 2, 63, 64, 127, 255, 256] :
                    [int.MinValue, -2, -1, 0, 1, 2, 3, 4, 5, 6, int.MaxValue];
                foreach (int n in inputs)
                {
                    object oracle = expected switch
                    {
                        "Units" or "One" => 7,
                        "Inspect" => n == 0 ? ScalarFailure.DivisionByZero : 7,
                        "Both" => n == 0 ? ScalarFailure.DivisionByZero : 7 + 8/n,
                        "Whole" => n == 0 ? 51 : 7,
                        "Notice" => n > 0 ? 1 : n == 0 ? 2 : int.MaxValue + n,
                        "Remainder" => 0,
                        "StrictPair" => 42,
                        "LazyPair" => n,
                        "Symbols" => 0x10437 + 3 + 2 + n.ToString(System.Globalization.CultureInfo.InvariantCulture).Length,
                        "Digits" => 100 + ((n & 7) ^ 1),
                        "BitValue" => n is < 0 or >= 64 ? ScalarFailure.Bounds : n is 0 or 1 or 63 ? 1 : 0,
                        "High" => 241,
                        "ForcedOverflow" => (n & 1) != 0 ? ScalarFailure.Overflow : 255,
                        "Narrowed" => 2L*n + 1 is > int.MaxValue or < int.MinValue ? ScalarFailure.Overflow : (int)(2L*n + 1),
                        "Unsigned" => (((n & 255) | 1) * 131071) >> 4,
                        "Octets" => n is >= 0 and <= 255 ? n : ScalarFailure.Overflow,
                        "Early" => n <= 2 ? 0 : n == 3 ? 2 : 5,
                        "RecoverSum" => 2 * Math.Max(0,n),
                        "Ignore" => n == 0 ? 37 : 2 * Math.Max(0,n),
                        "FromArray" => n > int.MaxValue-2 ? ScalarFailure.Overflow : n + 2,
                        "Columns" => n * Math.Max(0,n),
                        _ => throw new Exception(name)
                    };
                    List<IterationEvent> baseline = [], actual = [];
                    object reference = Observe(() => runner.RunChecked([n], default, new(100, baseline.Add)));
                    object compiled = Observe(() => kernel.Run([n], default, new(100, actual.Add)));
                    Check(oracle.Equals(reference) && oracle.Equals(compiled),
                        $"{name}({n}) expected {oracle} got {reference}, {compiled}");
                    Check(actual.SequenceEqual(baseline), $"iteration events differed on {name}({n})");
                }
            }
        }

        var owed = Compile(new EntryPackage(all.Definitions, ["Warehouse.StrictPair"]));
        // The left operand fails. The right one is still strict. A quota
        // on its loop or call escapes the surrounding Give recovery.
        Reject<IterationLimitException>(() => owed.Run([4], default, new(3)));
        Reject<EntryCallLimitException>(() => owed.Run([4], callLimit: 0));
        Check(owed.Run([4], default, new(4), 1) == 42, "strict sibling and recover");
        var lazy = Compile(new EntryPackage(all.Definitions, ["Warehouse.LazyPair"]));
        Check(lazy.Run([4], default, new(0), 0) == 4, "unused fallback");
        var sum = Compile(new EntryPackage(all.Definitions, ["Warehouse.RecoverSum"]));
        var ignore = Compile(new EntryPackage(all.Definitions, ["Warehouse.Ignore"]));
        Reject<ArgumentException>(() => sum.Run([]));
        Reject<ArgumentOutOfRangeException>(() => sum.Run([1], callLimit: -1));
        Check(ignore.Run([0], callLimit: 0) == 37, "dormant call quota");
        Reject<EntryCallLimitException>(() => sum.Run([3], callLimit: 0));
        Check(sum.Run([3], callLimit: 1) == 6, "call quota");
        Reject<IterationLimitException>(() => sum.Run([4], default, new(3)));
        Check(sum.Run([3], default, new(3)) == 6, "visit quota");
        var error = new OverflowException("Observer failed");
        int closed = 0;
        var observed = Reject<OverflowException>(() => sum.Run([4], default, new(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit && e.Visits == 2) throw error;
            if (e.Phase == IterationPhase.Close) ++closed;
        })));
        Check(ReferenceEquals(observed, error) && closed == 1, "observer treated as a Give failure");
        using var cancel = new CancellationTokenSource();
        var stop = Reject<OperationCanceledException>(() => sum.Run([4], cancel.Token, new(observe: e =>
        {
            if (e.Phase == IterationPhase.Visit) cancel.Cancel();
            if (e.Phase == IterationPhase.Close) ++closed;
        })));
        Check(stop.CancellationToken == cancel.Token && closed == 2, "cancel identity and drain");
        Reject<OperationCanceledException>(() => sum.Run([0], cancel.Token));
        Check(sum.Run([3]) == 6, "fresh call after cancellation");
        var nested = Compile(App("""
            public int Run(int n) {
                var total = 0;
                for(var row=0; row<n; row++) {
                    for(var col=0; col<row; col++) { total = total + row + col; }
                }
                return total;
            }
            """));
        Reject<IterationLimitException>(() => nested.Run([4], default, new(9)));
        Check(nested.Run([4], default, new(10)) == 18, "nested capture or visit count");
        Console.WriteLine($"PASS {checks} compiled column values, failure order, budgets and cursor checks");
    }
}
