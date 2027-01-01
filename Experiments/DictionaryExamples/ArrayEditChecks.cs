// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class BuilderChecks
{
    private static void ArrayEdits()
    {
        var source = Source("ArrayEdits");
        var library = GiveModule.Create("Give.ArrayEdits", [source]);
        var model = Compile(Source("ArrayEditCases"), [source], [library]);
        var expect = Expectations(model, "ArrayEditCases", cil: true);
        int[] values = [10, 11, 12, 13, 14];
        void Compare(int mode, int first, int length, int[] expected)
        {
            expect("Read", expected.Length, [mode, first, length, -1]);
            for (int i = 0; i < expected.Length; i++)
                expect("Read", expected[i], [mode, first, length, i]);
            expect("Read", ScalarFailure.Bounds, [mode, first, length, expected.Length]);
        }
        for (int first = 0; first <= values.Length; first++)
        {
            Compare(3, first, 0, [.. values[..first], 99, .. values[first..]]);
            if (first < values.Length)
                Compare(4, first, 0, [.. values[..first], .. values[(first + 1)..]]);
            for (int length = 0; length <= values.Length - first; length++)
            {
                int end = first + length;
                Compare(0, first, length, values[first..end]);
                Compare(1, first, length, [.. values[..first], .. values[end..]]);
                Compare(2, first, length, [.. values[..first], .. values, .. values[end..]]);
            }
        }
        foreach (int bad in new[] { int.MinValue, -1, 6, int.MaxValue })
        for (int mode = 0; mode < 5; mode++)
            expect("Read", ScalarFailure.Contract, [mode, bad, 0, -1]);
        foreach (var (first, length) in new[] { (0, -1), (1, int.MinValue), (5, 1), (3, 3), (2, int.MaxValue) })
        for (int mode = 0; mode < 3; mode++)
            expect("Read", ScalarFailure.Contract, [mode, first, length, -1]);
        expect("Read", ScalarFailure.Contract, [4, 5, 0, -1]);

        // Appending at the end must not walk the existing prefix again.
        const string entry = "ArrayEditCases.Grow";
        var runner = new EntryRunner(model.Link([entry], [])[entry], (_, _) => throw new Exception("Unexpected host"));
        var emitted = CompiledColumns.Compile(new EntryPackage(model.Definitions, [entry]));
        foreach (int n in new[] { 0, 1, 8, 128 })
        {
            var budget = new IterationOptions(2 * n);
            Check(runner.RunChecked([n], default, budget).Equals(n), "Checked append visit limit");
            Check(runner.Run([n], default, budget).Equals(n), "Prepared append visit limit");
            Check(emitted.Run([n], iterations: budget).Equals(n), "CIL append visit limit");
        }

        var pins = GiveModule.ReadMany([Pin(library)], new());
        foreach (string use in new[] { "InsertItem<A>(A[](), 0, B(1))", "SpliceItems<A>(A[](), 0, 0, B[]())" })
        {
            var bad = new SourceText($$"""
                namespace Refusal;
                import Give.ArrayEdits;
                private record A { int value; }
                private record B { int value; }
                public int main() { return Count({{use}}); }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([bad, source]), "MS3058");
            Reject<InvalidDataException>(() => new GivePackage([bad], modules: pins), "MS3058");
        }
        ActionRows(source, library);
    }

    [GiveRecord("ActionRows.Transition")] private sealed record Transition(int Destination, int[] Reductions);
    [GiveRecord("ActionRows.Edit")] private sealed record RowEdit(int Token, bool Remove, Transition Action);
    [GiveRecord("ActionRows.Request")] private sealed record RowRequest(RowEdit[] Original, RowEdit[] Changes, int[] Queries);
    [GiveRecord("ActionRows.View")] private sealed record RowView(int[] Tokens, Transition[] Actions, int[] Slots);
    [GiveRecord("ActionRows.Revision")] private sealed record RowRevision(RowView Before, RowView After);

    private static void ActionRows(SourceText source, GiveModule library)
    {
        var ids = Source("IdSets");
        var rows = Source("ActionRows");
        var pins = GiveModule.ReadMany([Pin(library), Pin(GiveModule.Create("IdSets", [ids]))], new());
        const string entry = "ActionRows.Revise";
        var direct = GivePackage.BindComponent<RowRequest, RowRevision>(entry, [rows, source, ids]);
        var pinned = GivePackage.BindComponent<RowRequest, RowRevision>(entry, [rows], pins);
        static RowEdit Put(int token, int target) => new(token, false, new(target, [token, target]));
        static RowEdit Drop(int token) => new(token, true, new(0, []));
        int[] queries = Enumerable.Range(0, 32).Reverse().ToArray();
        RowEdit[] original = [Put(31, 4), Put(7, 2), Put(2, 6)];
        RowEdit[] full = queries.Select(i => Put(i, 100 + i)).ToArray();
        foreach (var component in new[] { direct, pinned })
        foreach (bool strict in new[] { true, false })
        {
            void Compare(RowEdit[] before, RowEdit[] changes)
            {
                var request = new RowRequest(before, changes, queries);
                var revision = strict ? component.RunChecked(request) : component.Run(request);
                var expected = new SortedDictionary<int, Transition>();
                void Verify(RowEdit[] edits, RowView view)
                {
                    foreach (var edit in edits)
                    {
                        if (edit.Remove) expected.Remove(edit.Token);
                        else expected[edit.Token] = edit.Action;
                    }
                    int[] tokens = [.. expected.Keys];
                    Check(view.Tokens.SequenceEqual(tokens), "Token order changed");
                    Check(view.Slots.SequenceEqual(queries.Select(id => Array.IndexOf(tokens, id))), "Bad action lookup");
                    Check(view.Actions.Length == tokens.Length && view.Actions.Zip(expected.Values).All(pair =>
                        pair.First.Destination == pair.Second.Destination &&
                        pair.First.Reductions.SequenceEqual(pair.Second.Reductions)), "Transition moved to the wrong token");
                }
                Verify(before, revision.Before);
                Verify(changes, revision.After);
            }
            Compare([], []);
            Compare([], original);
            Compare(original, [Put(4, 12), Put(7, 9), Drop(2), Drop(31), Put(0, 17), Put(31, 1)]);
            Compare(full, queries.Where(i => i % 2 == 0).Select(Drop).ToArray());
            Compare(full, queries.Select(Drop).ToArray());
            void Refuse(RowRequest input, ScalarFailure failure)
            {
                var result = component.TryRun(input, strict);
                Check(result is ScalarResult<RowRevision>.Failure error && error.Kind == failure,
                    $"Expected {failure}, got {result}");
            }
            Refuse(new(original, [Drop(5)], []), ScalarFailure.Contract);
            Refuse(new(original, [Drop(2), Drop(2)], []), ScalarFailure.Contract);
            foreach (int bad in new[] { int.MinValue, -1, 32, int.MaxValue })
            {
                Refuse(new(original, [Put(bad, 0)], []), ScalarFailure.Bounds);
                Refuse(new(original, [Drop(bad)], []), ScalarFailure.Bounds);
                Refuse(new(original, [], [bad]), ScalarFailure.Bounds);
            }
        }
    }
}
