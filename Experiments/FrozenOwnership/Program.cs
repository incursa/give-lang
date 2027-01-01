// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using FrozenOwnership;
using static FrozenOwnership.Construction;

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
    checks++;
}
void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
void Invalid(Action action) => Reject<InvalidDataException>(action);
void Consumed(Action action) => Reject<ObjectDisposedException>(action);

const string row = "Demo.Row", grid = "Demo.Grid", book = "Demo.Book", other = "Other.Row";
Definition Define(string name, string element) => new(name, element,
    [new("Count", Body.Length), new("Item", Body.At), new("Copy", Body.CopyOut)]);
var leaf = Define(row, "int");
var rows = Define(grid, row);
var pages = Define(book, grid);
var types = new Family(leaf, rows, pages, Define(other, "int"));
Frozen Child(Frozen value, int index = 0) => (Frozen)value.Invoke("Item", index);
int Number(Frozen value, int index = 0) => (int)value.Invoke("Item", index);

// Different containers, different depths, the same rules.
int[] retained = [13, 21];
var result = Build(types, new Allocate(book, 1), new Allocate(grid, 2),
    new Allocate(row, 1), new Set(2, 0, 5), new Move(1, 0, 2),
    new Retain(row, retained), new Copy(5), new Move(1, 1, 6),
    new Move(0, 0, 1), new Freeze(0));
retained[0] = -1;
var page = Child(result);
Check(page.Invoke("Count") is 2 && Number(Child(page)) == 5 &&
    Number(Child(page, 1)) == 13 && Number(Child(page, 1), 1) == 21, "Explicit copy or nested move failed");
((int[])Child(page, 1).Invoke("Copy"))[0] = -2;
((Frozen[])page.Invoke("Copy"))[0] = Child(page, 1);
Check(Number(Child(page, 1)) == 13 && Number(Child(page)) == 5, "Getter leaked backing storage");
Check(Build(types, new Allocate(grid, 0), new Freeze(0)).Invoke("Count") is 0, "Empty container");
Invalid(() => result.Invoke("Set"));

// Cases that cannot be discharged even if the suspected member is never called.
foreach (var unsafeBody in new[] { Body.ReturnBacking, Body.Write, Body.CaptureWriter, Body.HostCall, (Body)99 })
{
    var bad = leaf with { Members = [.. leaf.Members, new("Later", unsafeBody)] };
    Invalid(() => new Family(pages, rows, bad));
    Invalid(() => new Family(bad with { Name = "Library.FrozenArray" }));
}
Invalid(() => new Family(pages, rows));
Invalid(() => new Family(Define(row, "view")));
Invalid(() => new Family(Define(row, row)));
Invalid(() => new Family(rows, Define(row, grid)));
Invalid(() => new Family(leaf, leaf));
Invalid(() => new Family(leaf with { Members = [new("Get", Body.At), new("Get", Body.Length)] }));

void Bad(params Step[] steps) => Invalid(() => Build(types, steps));
Bad(new Retain(row, retained), new Freeze(0));
Bad(new Retain(row, retained), new Set(0, 0, 9), new Freeze(0));
Bad(new Retain(row, retained), new Allocate(grid, 1), new Move(1, 0, 0), new Freeze(1));
Bad(new Allocate(row, 1), new Alias(0), new Freeze(0));
Bad(new Allocate(row, 1), new Freeze(0), new Set(0, 0, 2));
Bad(new Allocate(grid, 1), new Allocate(row, 1), new Move(0, 0, 1), new Set(1, 0, 9), new Freeze(0));
Bad(new Allocate(grid, 2), new Allocate(row, 1), new Move(0, 0, 1), new Move(0, 1, 1), new Freeze(0));
Bad(new Allocate(grid, 1), new Allocate(other, 1), new Move(0, 0, 1), new Freeze(0));
Bad(new Allocate(grid, 1), new Move(0, 0, 0), new Freeze(0));
Bad(new Allocate(grid, 1), new Move(0, 0, 2), new Allocate(row, 1), new Freeze(0));
Bad(new Allocate(grid, 1), new Freeze(0));
Bad(new Allocate(row, 1), new Allocate(row, 1), new Freeze(0));
Bad(new Allocate(row, 1), new Set(0, -1, 1), new Freeze(0));
Bad(new Allocate(row, 1), new Set(0, 1, 1), new Freeze(0));
Bad(new Allocate(row, Family.MaxLength + 1), new Freeze(0));
Bad(new Allocate(row, 1));
Bad(new Allocate(row, 1), new Unknown(), new Freeze(0));
Bad(new Allocate(row, 1), null!, new Freeze(0));
Bad(new Retain(row, null!), new Freeze(0));
Bad(new Allocate(grid, 1), new Allocate(row, 1), new Move(0, 0, 1), new Allocate(row, 1),
    new Move(0, 0, 3), new Freeze(0));
Check(retained[0] == -1, "Rejected construction wrote to caller storage");

// Vary only one bound. Every allocation belongs to the published tree.
Step[] Many(int last)
{
    var steps = new List<Step> { new Allocate(grid, 16) };
    for (int i = 0; i < 16; i++)
    {
        int id = steps.Count;
        steps.Add(new Allocate(row, i < 15 ? Family.MaxLength : last));
        steps.Add(new Move(0, i, id));
    }
    steps.Add(new Freeze(0));
    return steps.ToArray();
}
Check(Build(types, Many(Family.MaxLength - 16)).Invoke("Count") is 16, "Exact cell budget");
Bad(Many(Family.MaxLength - 15));

// Runtime backstop. Keep builder aliases deliberately and attempt actual writes.
var draft = new Frozen.Draft(types, row, 1);
var parent = new Frozen.Draft(types, grid, 1);
var rowToken = draft.StorageToken;
var parentToken = parent.StorageToken;
var alias = draft;
Action later = () => alias.Set(0, -3);
static void HostWrite(Frozen.Draft handle) => handle.Set(0, 99);
draft.Set(0, 34);
Invalid(() => parent.Freeze()); // failure leaves the draft usable
parent.Move(0, draft);
Consumed(() => draft.Set(0, -4));
Consumed(later);
Consumed(() => HostWrite(draft));
Consumed(() => draft.Freeze());
var published = parent.Freeze();
Consumed(() => parent.Move(0, new Frozen.Draft(types, row, 1)));
Consumed(() => parent.Freeze());
Check(rowToken == Child(published).StorageToken && parentToken == published.StorageToken,
    "Expected reference-identical storage at both moves");
Check(Number(Child(published)) == 34, "An alias mutated a frozen leaf");

var foreign = new Frozen.Draft(new Family(leaf), row, 1);
var target = new Frozen.Draft(types, grid, 1);
Invalid(() => target.Move(0, foreign));
foreign.Set(0, 8);
Check(Number(foreign.Freeze()) == 8, "Failed move consumed a mismatched child");

// Concurrent consumers of one live handle. Either winner is legal, exactly one succeeds.
var once = new Frozen.Draft(types, row, 1);
once.Set(0, 55);
Frozen? TryFreeze()
{
    try { return once.Freeze(); }
    catch (ObjectDisposedException) { return null; }
}
var winners = await Task.WhenAll(Task.Run(TryFreeze), Task.Run(TryFreeze));
Check(Number(winners.OfType<Frozen>().Single()) == 55, "Double consumption");
Console.WriteLine($"PASS {checks} ownership checks");

sealed record Unknown : Step;
