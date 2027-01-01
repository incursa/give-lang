// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class FirstInputChecks
{
    private const string Program = """
        namespace Platform;
        private record Pair { int first; int second; }
        private record Rack { Pair spare; int[] stock; }
        private Rack Pass(Rack rack) { return rack; }
        private int[] Increase(Rack rack) {
            return ReplaceAt(rack.stock, 0, rack.stock[0] + 1);
        }
        private int[] Keep(int[] old) { return old; }
        private int Next(int prior) { return prior+1; }
        public int Projections(int rows) {
            var left=0;
            var right=0;
            for(var i=0;i<rows;i++){
                var common=Next(i);
                left+=common;
                right+=common+Next(i+1);
            }
            return left+right;
        }
        public int Nested(int rows) {
            var total=0;
            var units=0;
            for (var i=0; i<rows; i++) {
                for (var j=0; j<3; j++) {
                    total=Next(total);
                    units+=j+1;
                }
            }
            return total+units;
        }
        public int Shift(int n, int left, int output) {
            var a = Append(int[](), left);
            var b = Append(int[](), 20);
            var c = Append(int[](), 30);
            for (var i = -9; i < n; i++) {
                var tmp = a;
                a = Increase(Pass(Rack(Pair(i, 1/(i-i)), b)));
                b = Keep(c);
                c = tmp;
            }
            if (output == 0) { return a[0]; }
            if (output == 1) { return b[0]; }
            return c[0];
        }
        public int Reset(int n, int bypass) {
            var a = Append(int[](), 5);
            var size = 0;
            for (var i=0; i<n; i++) {
                size = size + 1;
                a = if (i == bypass) { Append(int[](), 7) } else { Keep(a) };
            }
            return if (size < 0) { 0 } else { a[0] };
        }
        """;

    public static void Run()
    {
        var app = new GivePackage([new SourceText(Program, "Platform.gv")]);
        int checks = 0;
        foreach (string entry in new[] { "Platform.Shift", "Platform.Reset", "Platform.Nested", "Platform.Projections" })
        {
            var package = EntryPackage.Read(new EntryPackage(app.Model.Definitions, [entry]).Write());
            var link = package.Link([entry], [])[entry];
            var compiled = CompiledColumns.Compile(package);
            void Case(int[] args, int calls, long? visits, object expected, bool observe = false)
            {
                var runner = new EntryRunner(link, (_, _) => throw new Exception(), null, 65536, calls);
                var values = args.Cast<object>().ToArray();
                var options = new IterationOptions(visits, observe ? _ => { } : null);
                foreach (string mode in new[] { "checked", "prepared", "emitted" })
                {
                    object result;
                    try
                    {
                        result = mode switch
                        {
                            "checked" => runner.RunChecked(values, default, options),
                            "prepared" => runner.Run(values, default, options),
                            _ => compiled.Run(args, iterations: options, callLimit: calls)
                        };
                    }
                    catch (EntryCallLimitException) { result = "calls"; }
                    catch (IterationLimitException) { result = "visits"; }
                    catch (OverflowException) { result = "overflow"; }
                    if (!expected.Equals(result))
                        throw new Exception($"{entry} {mode}({string.Join(',', args)}) {calls}/{visits}: {result}, expected {expected}");
                    checks++;
                }
            }

            // The shared call is paid once per row. After eviction the
            // second field still owes its own call, even when the host
            // limits calls alone.
            if (entry == "Platform.Projections")
            {
                const int rows = 5121;
                const int total = 3 * (rows * (rows + 1) / 2) + rows;
                Case([rows], 2 * rows, null, total);
                Case([rows], 2 * rows, null, total, observe: true);
                Case([rows], 2 * rows - 1, null, "calls");
                Case([rows], rows, null, "calls");
                continue;
            }

            // The last row opens three inner visits before the first
            // Next call. Charging every inner visit up front would hide
            // which of the two limits stops the program first.
            if (entry == "Platform.Nested")
            {
                const int rows = 1281;
                Case([rows], 3 * rows, 4 * rows, 9 * rows);
                Case([rows], 3 * rows, 4 * rows, 9 * rows, observe: true);
                Case([rows], 3 * rows - 1, 4 * rows, "calls");
                Case([rows], 3 * rows, 4 * rows - 1, "visits");
                Case([rows], 0, rows + 2, "visits");
                Case([rows], 0, rows + 3, "calls");
                continue;
            }

            // Reset can sever the history before a single Keep call.
            // The condition reads the visit index before either branch.
            const int length = 6322;
            if (entry == "Platform.Reset")
            {
                Case([length,length-1], 0, length, 7);
                Case([length,17], length-18, length, 7);
                Case([length,17], length-19, length, "calls");
                Case([length,-1], length, length, 5);
                Case([length,-1], 0, length-1, "visits");
                continue;
            }

            // Trace the demanded lineage independently. Each turn sends
            // b through two calls to a, c through one to b, and a to c.
            // The stock projection is field 1 at leaf offset 2. Touching
            // the other field would divide by zero on every visit.
            for (int output = 0; output < 3; output++)
            {
                int field = output, calls = 0, added = 0;
                for (int i = 0; i < length; i++)
                {
                    calls += 2 - field;
                    if (field == 0) added++;
                    field = (field + 1) % 3;
                }
                int[] args = [length-9,10,output];
                int expected = 10 * (field + 1) + added;
                Case(args, calls, length, expected);
                Case(args, calls, length, expected, observe: true);
                Case(args, calls-1, length, "calls");
                Case(args, 0, length-1, "visits");
                args[1] = int.MaxValue;
                Case(args, calls, length, field == 0 ? "overflow" : expected);
            }
        }
        Console.WriteLine($"PASS {checks} first state demand, moving field, quota and reset checks");
    }
}
