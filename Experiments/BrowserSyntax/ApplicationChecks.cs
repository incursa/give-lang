// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal sealed partial class Checks
{
    private const string Identity = "\n\nprivate T Id<T>(T x) { return x; }";
    private const string Box = "\n\nrecord Box<T> { T value; }";
    private const string Duo = "\n\nrecord Duo<A, B> { A first; B second; }";

    private void GenericApplications()
    {
        var id = ProgramCase("identity", "x int id", "Id<int>(p.x)", Identity, 6, 2, 6);
        ProgramCase("inferredRecord", "x y pair copy left", "Id(Inputs(p.x, p.y)).x", Identity, 17, 4, 17);
        ProgramCase("genericRecordArgument", "x y pair inputs id right", "Id<Inputs>(Inputs(p.x, p.y)).y",
            Identity, int.MinValue, 9, 9);
        ProgramCase("genericGrouped", "x 1 + group int id", "Id<int>((p.x + 1))", Identity, -8, 1, -7);
        ProgramCase("genericBox", "x int box value", "Box<int>(p.x).value", Box, int.MaxValue, 0, int.MaxValue);
        ProgramCase("genericRecordField", "x y pair inputs box value left",
            "Box<Inputs>(Inputs(p.x, p.y)).value.x", Box, 5, 9, 5);
        const string steps = "x int box int boxType id value";
        const string expr = "Id<Box<int> >(Box<int>(p.x)).value";
        var doc = ProgramCase("nestedGeneric", steps, expr, Box + Identity, 11, 22, 11);
        ProgramCase("nestedBox", "x int box int boxType box value value",
            "Box<Box<int> >(Box<int>(p.x)).value.value", Box, -12, 0, -12);
        const string mixed = "x y pair x inputs int duo first right";
        var duo = ProgramCase("twoTypes", mixed, "Duo<Inputs, int>(Inputs(p.x, p.y), p.x).first.y",
            Duo, 31, -5, -5);
        ProgramCase("nestedDuo", "x y int box int int boxType duo second value",
            "Duo<int, Box<int> >(p.x, Box<int>(p.y)).second.value", Box + Duo, 21, 10, 10);
        LocateToken(mixed, duo, Find(duo.Text, ", int>"), "GenericCall", "types");
        LocateToken(mixed, duo, Find(duo.Text, "), p.x).first") + 1, "GenericCall", "arguments");
        LocateToken(mixed, duo, Find(duo.Text, ", B>"), "TypeParameters", "names");
        int adjacent = Find(doc.Text, "> >");
        LocateToken(steps, doc, adjacent, "GenericType", "close");
        LocateToken(steps, doc, adjacent + 2, "GenericCall", "greater");
        var outer = doc.Events.Single(e => e.Kind == "Token" && e.Start == adjacent + 2);
        Require(outer.Token.Leading == " " && outer.FullStart == adjacent + 1, "Joined generic closers.");
        Locate(steps, doc, adjacent + 1, Array.IndexOf(doc.Events, outer));
        LocateToken(steps, doc, Find(doc.Text, "int> >"), "TypeName", "identifier");
        LocateToken(steps, doc, Find(doc.Text, "Id<T>") + 2, "TypeParameters", "open");
        int field = Find(doc.Text, ").value") + 2;
        var wrong = Edit(steps, doc, field, "missing", expr.Replace(".value", ".missing"), declarations: Box + Identity);
        cases.Add(new("badGenericField", steps, wrong, field, 0, 0, null,
            new(field, "missing"), "name", "MS5100", new(field, "missing".Length)));
        var restored = Edit(steps, wrong, field, "value", expr, history: $"{field}:missing\n", declarations: Box + Identity);
        restored.Check(doc, "Repaired generic field");
        const string one = "x int id";
        int type = Find(id.Text, "int>(");
        foreach (string bad in new[] { "", "int[]", "int>(", "Box<int>", "1", "return" })
            Reject("BrowserEdit", one, "", id.Text, type, bad, true);
        Reject("BrowserEdit", one, "", id.Text, Find(id.Text, "int main"), "Inputs", true);
        Reject("BrowserEdit", steps, "", doc.Text, adjacent + 1, ">", true);
    }

    private void Collections()
    {
        ProgramCase("emptyCount", "int empty count", "Count(int[]())", "", 1, 2, 0);
        ProgramCase("appendCount", "int empty x append y append count",
            "Count(Append(Append(int[](), p.x), p.y))", "", 2, 5, 2);
        const string steps = "int empty x append y append 1 at";
        const string expr = "Append(Append(int[](), p.x), p.y)[1]";
        var doc = ProgramCase("index", steps, expr, "", 3, 19, 19);
        ProgramCase("replace", "int empty x append 0 y replace 0 at",
            "ReplaceAt(Append(int[](), p.x), 0, p.y)[0]", "", -11, 29, 29);
        ProgramCase("arrayOfRecords", "inputs empty y x pair append 0 at left",
            "Append(Inputs[](), Inputs(p.y, p.x))[0].x", "", -3, -7, -7);
        const string argument = "int empty x append int arrayType id 0 at";
        var applied = Preview(argument, "Id<int[]>(Append(int[](), p.x))[0]", Identity);
        Require(seed.Compare("Pilot.BrowserSource", argument) == applied.Text, "Array argument source mismatch.");
        int close = Find(applied.Text, "]>");
        LocateToken(argument, applied, close, "ArrayType", "close");
        // The checkout expects an index at the insertion point before ']'.
        cases.Add(new("arrayArgument", argument, applied, close, 0, 0, null,
            ErrorSlot: "close", Code: "GV2030", CheckoutSpan: new(close, 0)));
        int array = Find(doc.Text, "[]()");
        int index = Find(doc.Text, "[1]");
        LocateToken(steps, doc, array, "ArrayCreation", "left");
        LocateToken(steps, doc, array + 1, "ArrayCreation", "right");
        LocateToken(steps, doc, index, "Index", "open");
        LocateToken(steps, doc, index + 1, "Integer", "literal");
        LocateToken(steps, doc, index + 2, "Index", "close");
        var updated = Edit(steps, doc, index + 1, "0", expr.Replace("[1]", "[0]"));
        cases.Add(new("indexEdit", steps, updated, -1, 3, 19, 3, new(index + 1, "0")));
        Reject("BrowserEdit", steps, "", doc.Text, index, "0", true);
        Reject("BrowserEdit", steps, "", doc.Text, index + 1, "0]", true);
    }

    private void ApplicationRecovery()
    {
        const string missingType = "x type? id";
        var damaged = Preview(missingType, "Id</* type */>(p.x)", Identity);
        int point = Find(damaged.Text, "*/>") + 2;
        LocateToken(missingType, damaged, point, "TypeName", "identifier");
        cases.Add(new("missingType", missingType, damaged, point, 0, 0, null, ErrorSlot: "identifier"));
        var repaired = Edit(missingType, damaged, point, "int", "Id</* type */int>(p.x)", declarations: Identity);
        cases.Add(new("fixedType", missingType, repaired, -1, 5, 1, 5, new(point, "int")));
        LocateToken(missingType, repaired, point + 3, "GenericCall", "greater", $"{point}:int\n");
        Reject("BrowserEdit", missingType, "", damaged.Text, point - 1, "int", true);

        const string badType = "x type@ id";
        var skipped = Preview(badType, "Id<@int>(p.x)", Identity);
        int at = Find(skipped.Text, "@int");
        cases.Add(new("skippedType", badType, skipped, at, 0, 0, null, ErrorSlot: "identifier"));
        var fixedType = Edit(badType, skipped, at, "int", "Id<int>(p.x)", declarations: Identity);
        cases.Add(new("repairedType", badType, fixedType, -1, 33, 1, 33, new(at, "int")));

        const string missingIndex = "int empty x append ? at";
        var hole = Preview(missingIndex, "Append(int[](), p.x)[/* value */]");
        int bracket = Find(hole.Text, "*/]") + 2;
        LocateToken(missingIndex, hole, bracket, "Integer", "literal");
        cases.Add(new("missingIndex", missingIndex, hole, bracket, 0, 0, null));
        var indexed = Edit(missingIndex, hole, bracket, "0", "Append(int[](), p.x)[/* value */0]");
        LocateToken(missingIndex, indexed, bracket + 1, "Index", "close", $"{bracket}:0\n");
        cases.Add(new("fixedIndex", missingIndex, indexed, -1, 42, 1, 42, new(bracket, "0")));

        const string badItem = "int empty @ append 0 at";
        var item = Preview(badItem, "Append(int[](), @0)[0]");
        int fault = Find(item.Text, "@0");
        cases.Add(new("skippedItem", badItem, item, fault, 0, 0, null));
        var fixedItem = Edit(badItem, item, fault, "103", "Append(int[](), 103)[0]");
        cases.Add(new("repairedItem", badItem, fixedItem, -1, 2, 3, 103, new(fault, "103")));
    }

    private void ApplicationChecks()
    {
        GenericApplications();
        Collections();
        ApplicationRecovery();
        foreach (var invalid in new[] { "int", "inputs", "int arrayType", "x int +", "x x id", "int x box",
            "int boxType", "int box", "int empty x at int", "x empty", "int arrayType empty", "x arrayType",
            "x boxType", "x type? id", "x type@ id", "int empty x append ? at", "int empty @ append 0 at",
            "id", "box", "copy", "duo", "x y int duo", "x y int x duo", "first", "second", "value", "empty", "int empty append", "at", "count", "x 1 replace" })
            Reject("BrowserSource", invalid);
    }
}
