// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    private static void Slots()
    {
        var source = Source("SlotMap");
        var library = GiveModule.Create("Give.SlotMaps", [source]);
        var model = Compile(Source("SlotCases"), [source], [library]);
        var expect = Expectations(model, "SlotCases", cil: true);
        const ScalarFailure bounds = ScalarFailure.Bounds;
        const ScalarFailure contract = ScalarFailure.Contract;
        object[][] cases =
        [
            [11, 22, bounds], [33, 44, bounds], [55, 44, 66], [3, 0, 3], [3, 1, 4],
            [11, 44, -10], [11, 44, 77], [11, 44, contract], [0, 0, -1], [90, 90, contract],
            [contract, contract, 3], [contract], [0, 1, 2, 3], [11, 33, 33, 55], [2, 3, 3, 5],
            [11, 44, contract], [0, 1, 2], [11, 44, contract], [0, 1, -1], [33, 44, contract],
            [contract, 6, contract], [0, 1, 0, 0, 2], [11, 44, 33, 55, 66],
            [11, 44, bounds, bounds, bounds], [0, 1, bounds, bounds, bounds], [3, 3, contract],
            [33, 44, contract], [11, 44, contract], [11, 44, 88], [3], [3, 1, 4], [3, 3, contract]
        ];
        for (int mode = 0; mode < cases.Length; mode++)
        for (int id = 0; id < cases[mode].Length; id++)
            expect("Inspect", cases[mode][id], [mode, id]);

        foreach (int invalid in new[] { int.MinValue, -1, 3, int.MaxValue })
        foreach (int mode in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 16, 17, 18, 19, 20 })
            expect("Inspect", bounds, [mode, invalid]);
        foreach (int invalid in new[] { int.MinValue, -1, 4, int.MaxValue })
        foreach (int mode in new[] { 12, 13, 14 })
            expect("Inspect", contract, [mode, invalid]);
        foreach (int invalid in new[] { int.MinValue, -1, 5, int.MaxValue })
        foreach (int mode in new[] { 21, 22, 23, 24, 25, 26, 27, 28, 30, 31 })
            expect("Inspect", bounds, [mode, invalid]);
        expect("Visit", bounds, [0, 0, 0]);
        expect("Visit", contract, [1, 0, 3]);
        CheckSlotVisits(model);
        RefuseSlotUses(source, library);
        StockRooms(source, library);
    }

    private static void CheckSlotVisits(EntryPackage model)
    {
        const string entry = "SlotCases.Visit";
        var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        var emitted = CompiledColumns.Compile(new EntryPackage(model.Definitions, [entry]));
        // The two setup loops cost width + depth. Looking up the earliest
        // binding adds no scan. Leaving visits only the departing rows.
        foreach (var (width, depth) in new[] { (2, 1), (19, 9), (128, 3), (4, 128) })
        for (int mode = 0; mode < 4; mode++)
        {
            int expected = mode switch { 1 => depth + 99, 2 => width + 9, _ => 10 };
            int visits = width + depth + (mode switch { 2 => depth, 3 => 1, _ => 0 });
            object[] args = [width, depth, mode];
            foreach (var run in new Func<IterationOptions, object>[]
            {
                limit => runner.RunChecked(args, default, limit),
                limit => runner.Run(args, default, limit),
                limit => emitted.Run([width, depth, mode], iterations: limit)
            })
            {
                Check(run(new(visits)).Equals(expected), $"Lookup {width}/{depth}/{mode} exceeded {visits} visits");
                Reject<IterationLimitException>(() => run(new(visits - 1)));
            }
        }
    }

    private static void RefuseSlotUses(SourceText source, GiveModule library)
    {
        var pins = GiveModule.ReadMany([Pin(library)], new());
        (string code, string use)[] invalid =
        [
            ("MS3058", "return SlotDepth(BindSlot<A>(NewSlotMap<A>(), 0, B(1)));"),
            ("MS3058", "return SlotDepth(AssignSlot<A>(NewSlotMap<A>(), 0, B(1)));"),
            ("MS5108", "return SlotLevel<int>(NewSlotMap<int>(), \"name\");"),
            ("GV2090", "return Count(NewSlotMap<int>().heads);"),
            ("GV2090", "return NewSlotMap<int>().count;")
        ];
        foreach (var (code, use) in invalid)
        {
            var app = new SourceText($$"""
                namespace Refusal;
                import Give.SlotMaps;
                private record A { int id; }
                private record B { int id; }
                public int main() { {{use}} }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([app, source]), code);
            Reject<InvalidDataException>(() => new GivePackage([app], modules: pins), code);
        }
    }
}
