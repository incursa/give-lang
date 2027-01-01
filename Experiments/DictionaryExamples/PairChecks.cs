// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    public static void CheckPairs()
    {
        var source = Load("PairDictionary.gv");
        var client = Load("Fixtures.gv");
        var wire = GiveModule.Create("PairCollections", [source]).Write();
        var library = GiveModule.Read(wire, Pin(wire));
        var original = new GivePackage([source, client]).Model.Write();
        var pinned = new GivePackage([client], modules: [library]).Model.Write();
        Check(original.SequenceEqual(pinned), "Pair library changed the model after pinning");
        var model = EntryPackage.Read(pinned);
        var exports = model.Link(model.Exports, []);
        void Expect(string name, object expected, params object[] args)
        {
            var runner = new EntryRunner(exports["League." + name], (_, _) => throw new Exception("Unexpected host"));
            foreach (bool strict in new[] { true, false })
            {
                object actual;
                try { actual = strict ? runner.RunChecked(args) : runner.Run(args); }
                catch (Exception e) when (expected is ScalarFailure && ScalarRunner.Classify(e) is { } failure)
                {
                    actual = failure;
                }
                Check(actual.Equals(expected), $"{name} checked={strict} expected {expected}, got {actual}");
            }
        }

        Expect("Margin", 0, 1, 2, -1);
        Expect("Margin", 2, 2, 1, -1);
        Expect("Margin", -1, 1, 3, -1);
        Expect("Margin", 9, 2, 3, 9);
        Expect("Margin", ScalarFailure.Contract, 3, 1, -1);
        Expect("Schedule", 4, 3, 2);
        Expect("Schedule", ScalarFailure.Contract, 1, 2);
        Expect("Correct", 4, 1, 2);
        Expect("Correct", 1, 2, 1);
        Expect("Correct", ScalarFailure.Contract, 2, 3);
        Expect("Position", 0, 1, 2);
        Expect("Position", 1, 2, 1);
        Expect("Position", 2, 1, 3);
        Expect("Position", -1, 1, 1);
        Expect("SeatPrice", 25, 1, 1);
        Expect("SeatPrice", 15, 1, 2);
        Expect("SeatPrice", -1, 2, 1);
        Expect("SeatPrice", -1, int.MinValue, int.MaxValue);

        var invalid = new SourceText(client.Text.Replace("equality(id);", ""), "Invalid.gv");
        Throws<InvalidDataException>(() => new GivePackage([source, invalid]), "GV2089");
        Throws<InvalidDataException>(() => new GivePackage([invalid], modules: [library]), "GV2089");
        var exposed = new SourceText("""
            namespace Client;
            import PairCollections;
            public int Size() {
                var table = EmptyPairs<int, int>();
                return Count(table.first);
            }
            """, "Client.gv");
        Throws<InvalidDataException>(() => new GivePackage([source, exposed]), "GV2090");
        Throws<InvalidDataException>(() => new GivePackage([exposed], modules: [library]), "GV2090");
        Console.WriteLine($"{count} ordered pair dictionary checks passed");
    }
}
