// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    private static void IdSets()
    {
        var source = Source("IdSets");
        var library = GiveModule.Create("IdSets", [source]);
        // Public integer helpers also qualify as entries when supplied as
        // source. Compare the same entry set on both paths.
        var model = Compile(Source("IdSetCases"), [source], [library], ["IdSetCases.main"]);
        var expect = Expectations(model, "IdSetCases", cil: true);
        int[] sets = [0, -1, int.MaxValue, int.MinValue, 1, -2, 0x55555555, ~0x55555555,
            0x12345678, -0x12345678, 0xffff, ~0xffff, 0x10001, 0x40018002];
        foreach (int bits in sets)
        {
            int[] members = Enumerable.Range(0, 32).Where(id => (bits & (1 << id)) != 0).ToArray();
            expect("main", members.Length, [4, bits, 0, 0]);
            for (int id = 0; id < 32; id++)
            {
                int index = Array.IndexOf(members, id);
                expect("main", 1 << id, [0, bits, id, 0]);
                expect("main", bits | (1 << id), [1, bits, id, 0]);
                expect("main", bits & ~(1 << id), [2, bits, id, 0]);
                expect("main", index < 0 ? 0 : 1, [3, bits, id, 0]);
                expect("main", members.Count(member => member < id), [5, bits, id, 0]);
                expect("main", index, [6, bits, id, 0]);
                expect("main", id < members.Length ? members[id] : -73, [7, bits, id, -73]);
            }
            foreach (int slot in new[] { int.MinValue, -1, members.Length, 32, int.MaxValue })
                expect("main", int.MinValue, [7, bits, slot, int.MinValue]);
            foreach (int other in sets)
            {
                expect("main", bits | other, [8, bits, 0, other]);
                expect("main", bits & other, [9, bits, 0, other]);
                expect("main", bits & ~other, [10, bits, 0, other]);
            }
        }
        foreach (int invalid in new[] { int.MinValue, -1, 32, int.MaxValue })
        foreach (int bits in new[] { 0, -1 })
        foreach (int op in new[] { 0, 1, 2, 3, 5, 6 })
            expect("main", ScalarFailure.Bounds, [op, bits, invalid, 0]);

        var pins = GiveModule.ReadMany([Pin(library)], new());
        foreach (string invalid in new[] { "SingleId(true)", "FindId(0, \"3\")", "IdAtOr(1, 0, false)" })
        {
            var caller = new SourceText($$"""
                namespace Refusal;
                import IdSets;
                public int main() { return {{invalid}}; }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([caller, source]), "MS5108");
            Reject<InvalidDataException>(() => new GivePackage([caller], modules: pins), "MS5108");
        }
    }
}
