// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Give.ScopedTrial;

namespace ScopedStudy;

internal static class Adversarial
{
    internal static void Run(string source)
    {
        int checkedCases = 0;
        void Refuse(Action action, string part)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                checkedCases++;
                return;
            }
            throw new InvalidOperationException("Expected a scoped rejection containing " + part);
        }

        var holder = new Product("Holder", true, [new("payload", "view")]);
        var good = new Rule("Good", ["view"], "int", [new("Const", [], 42)], 2);
        var identity = new Rule("Identity", ["view"], "view", [], 1);
        var helper = new Rule("Helper", ["view"], "int", [new("ByteCount", [1])], 2);
        var check = new Rule("Valid", ["view"], "bool", [new("Const", [], 1), new("Truth", [2])], 3);
        var needs = holder with { Validator = "Valid" };
        var root = new Product("Root", false, [new("child", "Holder")]);
        void Invalid(Product[] types, Rule[] rules, string message) =>
            Refuse(() => new ScopeModule(types, [good, .. rules]), message);

        Invalid([holder with { Scoped = false }], [], "scoped record");
        Invalid([holder, root], [], "scoped record");
        Invalid([holder, holder], [], "layout");
        Invalid([holder with { Fields = [] }], [], "layout");
        Invalid([holder with { Fields = [null!] }], [], "field");
        Invalid([holder with { Fields = [new("p", "view"), new("p", "int")] }], [], "field");
        Invalid([holder with { Fields = [new("p", "Nowhere")] }], [], "field");
        Invalid([root, holder with { Scoped = false, Fields = [new("r", "Root")] }], [], "cyclic");
        Invalid([needs], [], "validator");
        Invalid([needs], [check with { Inputs = ["bytes"] }], "validator");
        Invalid([needs], [check with { Output = "int", Result = 2 }], "validator");
        Invalid([needs], [check with { Code = [new("new.Holder", [1]), new("Const", [], 1), new("Truth", [3])], Result = 4 }], "cyclic");
        Invalid([], [helper with { Code = [new("call.Helper", [1])] }], "cyclic");
        Invalid([], [helper with { Code = [new("ByteCount", [2])] }], "operand");
        Invalid([], [helper with { Code = [new("ByteCount", [0])] }], "operand");
        Invalid([], [helper with { Code = [new("Const", [])] }], "literal");
        Invalid([], [helper with { Code = [new("Retain", [1], 0)] }], "literal");
        Invalid([], [helper with { Code = [new("ByteCount", [1]), new("call.Await", [1])] }], "invalid call");
        Invalid([], [helper with { Output = "bytes", Result = 1 }], "incorrect result");
        Invalid([], [helper with { Inputs = ["task"] }], "signature");
        Invalid([], [helper with { Inputs = default }], "signature");
        Invalid([], [helper with { Inputs = [.. Enumerable.Repeat("int", 33)] }], "signature");
        Invalid([], [helper with { Code = [.. Enumerable.Repeat(new Instruction("Const", [], 0), 256)] }], "size");
        foreach (string op in new[] { "Host", "Await", "Suspend", "Invoke", "Add", "Select", "Require",
            "Slice", "field.unknown", "new.Ghost", "call.Missing" })
            Invalid([], [helper with { Code = [new(op, [1])] }], "invalid " + op);

        var both = new Rule("Two", ["view", "view", "bool"], "int",
            [new("ByteCount", [1]), new("Const", [], 0), new("Slice", [2, 5, 4]),
             new("ByteCount", [6]), new("Add", [4, 7])], 8);
        var module = new ScopeModule([needs], [check, helper, identity, both]);
        Refuse(() => module.Bind("Identity"), "Cannot publish");
        Refuse(() => module.Bind("Unknown"), "Unknown callback");
        Refuse(() => module.Bind("Two").Split(4), "borrowed input 2");
        Refuse(() => module.Bind("Helper").Split(0), "owned scalar");
        Refuse(() => module.Bind("Helper").Split(3), "owned scalar");

        // Acyclic reuse can still cost exponential work in this trial adapter.
        Rule Repeated(int n) => new("Chain" + n, ["view"], "int",
            [new("call.Chain" + (n - 1), [1]), new("call.Chain" + (n - 1), [1]), new("Add", [2, 3])], 4);
        Rule[] chain = [good with { Name = "Chain0" }, .. Enumerable.Range(1, 13).Select(Repeated)];
        Refuse(() => new ScopeModule([], chain).Bind("Chain13"), "4096 visits");
        var longChain = Enumerable.Range(1, 64).Select(Repeated);
        Invalid([], [chain[0], .. longChain], "deep dependency");

        foreach (var (body, expected) in new (string, string)[] {
            ("int Broken(view a) { return a; }", "incorrect result"),
            ("int Broken(view a) { var p = (int i) => ByteAt(a,i); return p; }", "bound value"),
            ("int Broken(view a) { var p = (int a) => a; return p(7); }", "hidden name"),
            ("int Broken(view a) { var p = (int i) => ByteAt(a,a); return 7; }", "invalid ByteAt"),
            ("int Broken(view a) { return Await(a); }", "unsupported trial"),
            ("int Broken(view a) { return Missing(a); }", "unsupported trial"),
            ("public int Broken(view a) { return 0; }", "only private"),
            ("int Broken(view a) { return ByteAt(a,0).bogus; }", "unknown field"),
            ("int Broken(view a) { return Broken(a); }", "cyclic")
        }) Refuse(() => new GiveSource(source + "\n" + body), expected);
        Refuse(() => new GiveSource(source.Replace("scoped record", "record")), "scoped record");
        Console.WriteLine($"PASS {checkedCases} malformed, dormant, escaping, multi-owner and bounded expansion controls");
    }
}
