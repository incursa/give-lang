// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using Monad.Compiler;
using Monad.Library;
using Monad.MapExecution;

internal static partial class RecordCilChecks
{
    private static void LoopResults()
    {
        // Build and reopen a library separately. The repeated Point must
        // have one CLR identity across the input and both result fields.
        var source = new SourceText("""
            namespace Inventory;
            public record Point { int count; int total; }
            public record Report { Point before; Point after; bool changed; }
            public Report CountItems(Point input) requires(input.count <= 100000) {
                var count = 0;
                var total = input.total;
                for (var i = 0; i < input.count; i++) {
                    total += i;
                    count += 1;
                }
                return Report(input, Point(count,total), count > 0);
            }
            """, "Inventory.gv");
        var bytes = GiveModule.Create("Inventory", [source]).Write();
        var library = GiveModule.Read(bytes, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        var caller = SyntaxTree.ParseGiveText(new SourceText("""
            namespace Depot;
            import Inventory;
            public Report main(Point input) { return CountItems(input); }
            """, "Depot.gv"));
        var compilation = library.Link(caller).Plan();
        var kernel = new Kernel(compilation.Scalar ?? throw new Exception(string.Join(", ", compilation.Diagnostics)));
        var parameters = kernel.Run.GetParameters();
        var fields = parameters[1].ParameterType.GetElementType()!.GetFields();
        if (fields[0].FieldType != parameters[0].ParameterType || fields[1].FieldType != fields[0].FieldType)
            throw new Exception("Expected one shared CLR Point type.");
        var il = kernel.Run.GetMethodBody()!.GetILAsByteArray()!;
        var ops = FixedEditCilChecks.Decode(il).ToArray();
        int loops = FixedEditCilChecks.Instructions(il).Count(i =>
            i.Op == OpCodes.Brtrue && BitConverter.ToInt32(il, i.Operand) < 0);
        if (loops != 1 || ops.Count(op => op == OpCodes.Stobj) != 1 ||
            ops.Any(op => op == OpCodes.Call || op == OpCodes.Box || op == OpCodes.Newarr))
            throw new Exception("Expected a single inline loop and atomic record publication.");

        static PublishedRecord Point(int count, int total) => Record("Point", ("count", count), ("total", total));
        foreach (int n in new[] { -1, 0, 1, 5, 20, 100001 })
        foreach (int opening in new[] { 0, -3, int.MaxValue })
        {
            var input = Point(n, opening);
            int visits = Math.Max(0, n);
            long sum = opening + (long)visits * (visits - 1) / 2;
            int status = n > 100000 ? 4 : sum > int.MaxValue ? 1 : 0;
            kernel.Check(input, status, status != 0 ? null : Record("Report", ("before", input),
                ("after", Point(visits, (int)sum)), ("changed", visits > 0)));
        }
        // One visit past the legacy fold limit, reaching exactly int.MaxValue.
        var longRun = Point(65537, -32769);
        kernel.Check(longRun, 0, Record("Report", ("before", longRun),
            ("after", Point(65537, int.MaxValue)), ("changed", true)));

        // A skipped or overwritten fault stays hidden. Once two live
        // fields fail, publication order, not update order, decides.
        foreach (bool reverse in new[] { false, true })
        {
            var ordered = new Kernel(Compile($$"""
                public record Pair { int first; int second; }
                public Pair main(int n) {
                    var x = 1;
                    var y = 2;
                    for (var i = 0; i < n; i++) {
                        x = if (i == 0) { 1 / i } else { i };
                        y = Require(i > 0, i + 10);
                    }
                    return Pair({{(reverse ? "y,x" : "x,y")}});
                }
                """));
            ordered.Check(0, 0);
            ordered.Check(1, reverse ? 4 : 2);
            ordered.Check(2, 0, Record("Pair", ("first", reverse ? 11 : 1), ("second", reverse ? 1 : 11)));
        }

        var nested = new Kernel(Compile("""
            public record Invoice { int hours; int charge; }
            public Invoice main(int days) {
                var charge = 0;
                for (var i = 1; i < days; i++) {
                    for (var j = 0; j < i; j++) { charge += 120 / (days - j - 2); }
                }
                return Invoice(days,charge);
            }
            """));
        foreach (int n in new[] { -2, 0, 1, 2, 3, 5 }) nested.Check(n, n <= 1 ? 0 : 2);

        Reject(() => Cil.EmitRecord(Compile("""
            public record Answer { int total; }
            public Answer main(int n) {
                var total = 0;
                for (var i = 0; i < n; i++) { total += ByteCount(Byte(i)); }
                return Answer(total);
            }
            """)));
    }
}
