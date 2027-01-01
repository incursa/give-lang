// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    [GiveRecord("Ledger.Posting")] private readonly record struct Posting(int Number, int Cents);
    [GiveRecord("Ledger.Batch")] private sealed record Batch(string Account, Posting[] Entries);
    [GiveRecord("Ledger.Correction")] private readonly record struct Correction(int Position, int Cents);
    [GiveRecord("Ledger.Request")] private sealed record Request(Batch[] Batches, string Account, Correction[] Edits);
    [GiveRecord("Ledger.Statement")] private sealed record Statement(string Account, Posting[] Entries, int Balance);
    [GiveRecord("Ledger.Audit")] private sealed record Audit(Statement[] Before, Statement[] After);

    private static void Ledger()
    {
        var source = Load("Ledger");
        var library = GiveModule.CreateWithImports("Ledger", [source], [Lists, Indexes], new());
        var pins = GiveModule.ReadMany([Pin(library), Pin(Lists), Pin(Indexes)], new());
        var relay = new SourceText("""
            namespace Accounts;
            import Ledger;
            public Audit Reconcile(Request journal) { return Review(journal); }
            """, "Accounts.gv");
        var edited = GiveModule.Create("Give.Sequences", [new(Sequences.Text + "\n", Sequences.Path)]);
        Throws<InvalidDataException>(() => GiveModule.ReadMany([Pin(library), Pin(edited), Pin(Indexes)], new()),
            "Stale pin");

        var direct = GivePackage.BindComponent<Request, Audit>("Ledger.Review", [source, Sequences, Index]);
        var mixed = GivePackage.BindComponent<Request, Audit>("Ledger.Review", [source], [Lists, Indexes]);
        var linked = GivePackage.BindComponent<Request, Audit>("Accounts.Reconcile", [relay], pins);
        foreach (var client in new[] { direct, mixed, linked })
        foreach (bool reference in new[] { true, false })
        {
            Audit Run(Request request) => reference ? client.RunChecked(request) : client.Run(request);
            void Reject(Request request, ScalarFailure kind)
            {
                var result = client.TryRun(request, reference);
                Check(result is ScalarResult<Audit>.Failure failure && failure.Kind == kind,
                    $"Expected ledger failure {kind}, got {result}");
            }

            // Grow through several bucket widths with uneven, repeated batches.
            foreach (int width in new[] { 2, 7, 8, 15, 16, 33 })
            {
                string Name(int i) => i switch { 0 => "Aa", 1 => "BB", _ => "account" + i };
                var batches = Enumerable.Range(0, width * 2 + 1).Select(i =>
                    new Batch(Name(i % width), Enumerable.Range(0, i % 4)
                        .Select(j => new Posting(i * 4 + j + 1, i - j)).ToArray())).ToArray();
                var expected = batches.GroupBy(b => b.Account, StringComparer.Ordinal)
                    .Select(g => (Name: g.Key, Entries: g.SelectMany(b => b.Entries).ToArray())).ToArray();
                Correction[] edits = [new(0, -100), new(0, 0), new(expected[1].Entries.Length - 1, -7)];
                var result = Run(new(batches, "BB", edits));
                Check(result.Before.Length == width && result.After.Length == width, "Lost an account");
                for (int i = 0; i < width; i++)
                {
                    var (name, before) = expected[i];
                    var after = before.ToArray();
                    if (name == "BB")
                        foreach (var edit in edits)
                            after[edit.Position] = after[edit.Position] with { Cents = edit.Cents };
                    void Verify(Statement actual, Posting[] entries) =>
                        Check(actual.Account == name && actual.Balance == entries.Sum(p => p.Cents) &&
                            actual.Entries.SequenceEqual(entries), $"Wrong statement for {name}");
                    Verify(result.Before[i], before);
                    Verify(result.After[i], after);
                }
            }

            Posting[] shared = [new(1, 25)];
            var input = new Request([new("A", shared), new("B", shared), new("A", shared)], "A", [new(0, -5)]);
            var audit = Run(input);
            audit.After[0].Entries[1] = new(7, 99);
            Check(shared[0] == new Posting(1, 25) && audit.Before[0].Entries[1] == shared[0] &&
                audit.After[1].Entries[0] == shared[0] && Run(input).After[0].Balance == 20,
                "Returned statements shared writable storage");
            var empty = Run(new([new("A", [])], "A", []));
            Check(empty.Before is [{ Entries.Length: 0, Balance: 0 }] &&
                empty.After is [{ Entries.Length: 0, Balance: 0 }], "Lost an empty account");

            Reject(new([], "A", []), ScalarFailure.Contract);
            Reject(input with { Account = "a" }, ScalarFailure.Contract);
            Reject(new([new("A", [new(0, 3)])], "A", []), ScalarFailure.Contract);
            Reject(new([new("A", [])], "A", [new(0, 3)]), ScalarFailure.Bounds);
            foreach (int position in new[] { -1, 2, int.MaxValue })
                Reject(input with { Edits = [new(position, 3), new(0, 7)] }, ScalarFailure.Bounds);
            Reject(input with { Edits = [new(0, int.MaxValue)] }, ScalarFailure.Overflow);
            Reject(new([new("A", [new(1, int.MaxValue), new(2, 1)])], "A", [new(0, 0)]),
                ScalarFailure.Overflow);
        }
    }
}
