// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal sealed partial class Checks
{
    private const string Total = "\n\nint Total(int n, int acc) {\n    if (n <= 0) { return acc; }\n" +
        "    return Total(n - 1, acc + n);\n}";
    private const string Envelope = "\n\nrecord Envelope { Inputs payload; }";
    private const string Unwrap = "\n\nInputs Unwrap(Envelope item) {\n    return item.payload;\n}";

    private Observation ProgramCase(string name, string steps, string expression, string declarations, int x, int y, int? value)
    {
        var doc = Preview(steps, expression, declarations);
        Require(seed.Compare("Pilot.BrowserSource", steps) == doc.Text, $"{name} source mismatch.");
        cases.Add(new(name, steps, doc, -1, x, y, value));
        return doc;
    }

    private void LocateToken(string steps, Observation doc, int start, string kind, string slot, string history = "")
    {
        int row = Array.FindIndex(doc.Events, e => e.Kind == "Token" && e.Start == start && e.Slot == slot);
        Require(row > 0 && doc.Events[doc.Events[row].Parent].Kind == kind, $"Missing {kind}.{slot} at {start}.");
        Locate(steps, doc, start, row, history);
        if (doc.Events[row].End > start + 1) Locate(steps, doc, doc.Events[row].End - 1, row, history);
    }

    private void Recursion()
    {
        const string steps = "x y total";
        const string expr = "Total(p.x, p.y)";
        var doc = ProgramCase("recursive", steps, expr, Total, 4, 5, 15);
        ProgramCase("terminal", "x group y total", "Total((p.x), p.y)", Total, -5, 17, 17);
        ProgramCase("initial", "x y total 3 +", "Total(p.x, p.y) + 3", Total, 0, -1, 2);
        ProgramCase("repeated", "x y total y x total -", "Total(p.x, p.y) - Total(p.y, p.x)", Total, 4, 2, 5);
        ProgramCase("recursiveOverflow", "x 1 + y total", "Total(p.x + 1, p.y)", Total, 1, int.MaxValue, null);
        LocateToken(steps, doc, Find(doc.Text, "if ("), "Branch", "keyword");
        LocateToken(steps, doc, Find(doc.Text, "<="), "Comparison", "operatorToken");
        LocateToken(steps, doc, Find(doc.Text, "Total(p."), "Name", "identifier");
        int call = Find(doc.Text, "Total(n -");
        LocateToken(steps, doc, call, "Name", "identifier");
        int step = Find(doc.Text, "1, acc");
        var stride = Edit(steps, doc, step, "2", expr, declarations: Total.Replace("n - 1", "n - 2"));
        cases.Add(new("stride", steps, stride, -1, 4, 5, 11, new(step, "2")));
        var stuck = Edit(steps, doc, step, "0", expr, declarations: Total.Replace("n - 1", "n - 0"));
        LocateToken(steps, stuck, call, "Name", "identifier", $"{step}:0\n");
        cases.Add(new("stuck", steps, stuck, call, 0, 0, null, new(step, "0"), "identifier", "MS5110"));
        Reject("BrowserEdit", steps, "", doc.Text, Find(doc.Text, "<=") + 1, "0", true);
        Reject("BrowserEdit", steps, "", doc.Text, step, "1 + n", true);
    }

    private void NestedRecords()
    {
        const string steps = "x y pair wrap payload left";
        const string expr = "Envelope(Inputs(p.x, p.y)).payload.x";
        var doc = ProgramCase("nested", steps, expr, Envelope, int.MinValue, 42, int.MinValue);
        ProgramCase("groupedNested", "x y pair wrap group payload right",
            "(Envelope(Inputs(p.x, p.y))).payload.y", Envelope, 2, 8, 8);
        ProgramCase("nestedCall", "y x pair wrap unwrap left",
            "Unwrap(Envelope(Inputs(p.y, p.x))).x", Envelope + Unwrap, -2, 8, 8);
        ProgramCase("nestedRecursion", "x y total y pair wrap unwrap left",
            "Unwrap(Envelope(Inputs(Total(p.x, p.y), p.y))).x", Total + Envelope + Unwrap, 3, 7, 13);
        ProgramCase("unusedOverflow", "x y 1 + pair wrap payload left",
            "Envelope(Inputs(p.x, p.y + 1)).payload.x", Envelope, 9, int.MaxValue, 9);
        ProgramCase("usedOverflow", "x y 1 + pair wrap payload right",
            "Envelope(Inputs(p.x, p.y + 1)).payload.y", Envelope, 9, int.MaxValue, null);
        int field = Find(doc.Text, "payload.x");
        int leaf = field + "payload.".Length;
        LocateToken(steps, doc, field, "Member", "name");
        LocateToken(steps, doc, leaf, "Member", "name");
        LocateToken(steps, doc, Find(doc.Text, "payload;"), "Field", "name");
        var switched = Edit(steps, doc, leaf, "y", expr[..^1] + "y", declarations: Envelope);
        cases.Add(new("nestedEdit", steps, switched, -1, -3, 21, 21, new(leaf, "y")));
        var wrong = Edit(steps, doc, field + 3, "unrecognized", expr.Replace("payload", "unrecognized"),
            declarations: Envelope);
        LocateToken(steps, wrong, field, "Member", "name", $"{field + 3}:unrecognized\n");
        cases.Add(new("unknownMember", steps, wrong, field, 0, 0, null, new(field + 3, "unrecognized"), "name"));
        var missing = Edit(steps, doc, leaf, "other", expr[..^1] + "other", declarations: Envelope);
        cases.Add(new("unknownLeaf", steps, missing, leaf, 0, 0, null, new(leaf, "other"), "name"));
        Reject("BrowserEdit", steps, "", doc.Text, field, "x.payload", true);

        const string hole = "x ? pair wrap payload left";
        var damaged = Preview(hole, "Envelope(Inputs(p.x, /* value */)).payload.x", Envelope);
        int point = Find(damaged.Text, "*/))") + 2;
        LocateToken(hole, damaged, point, "Integer", "literal");
        cases.Add(new("nestedHole", hole, damaged, point, 0, 0, null));
        var repaired = Edit(hole, damaged, point, "123", "Envelope(Inputs(p.x, /* value */123)).payload.x",
            declarations: Envelope);
        LocateToken(hole, repaired, Find(repaired.Text, "payload.x"), "Member", "name", $"{point}:123\n");
        cases.Add(new("nestedRepair", hole, repaired, -1, 42, 0, 42, new(point, "123")));

        const string grouped = "x ? group pair wrap payload left";
        var incomplete = Preview(grouped, "Envelope(Inputs(p.x, (/* value */))).payload.x", Envelope);
        int insertion = Find(incomplete.Text, "*/)))") + 2;
        LocateToken(grouped, incomplete, insertion, "Integer", "literal");
        // Empty parentheses start a possible lambda in the checkout. It
        // expects an arrow after ')'. The Give parser expects an operand.
        cases.Add(new("groupedHole", grouped, incomplete, insertion, 0, 0, null,
            Code: "MS2001", CheckoutSpan: new(insertion + 1, 0)));
        LocateToken(grouped, incomplete, insertion + 1, "Call", "close");

        const string sum = "x 1 ? + group pair wrap payload left";
        var operand = Preview(sum, "Envelope(Inputs(p.x, (1 + /* value */))).payload.x", Envelope);
        int right = Find(operand.Text, "*/)))") + 2;
        LocateToken(sum, operand, right, "Integer", "literal");
        cases.Add(new("groupedSumHole", sum, operand, right, 0, 0, null));
    }

    private void ConstructChecks()
    {
        Recursion();
        NestedRecords();
        foreach (var bad in new[] { "total", "x total", "x y total total", "pair", "y pair", "wrap", "unwrap",
            "payload", "left", "right", "x y pair wrap x", "x ? pair wrap payload left" })
            Reject("BrowserSource", bad);
    }
}
