// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

public static class CaptureChecks
{
    private const string Pair = "record.Pair.spare.int.delta.int@unit.Meter";

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            checks++;
        }

        static NamedPlan Body(string name, params Activity[] code) =>
            new("Meter." + name, Plan.Create([.. code], code.Length));
        static Activity Arg(int id, string type = "int") =>
            new(id, Form.Argument, "Parameter", type, [], [], [], Literal: id - 1);
        static Activity Number(int id, int n) =>
            new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
        static Activity Op(int id, string name, string type, params int[] inputs) =>
            new(id, Form.Apply, name, type, [.. inputs], [], []);

        // The step owns state and item. Formal 3 is a dormant fault and
        // formal 4 is read through an ordinary private helper.
        var read = Body("Read", Arg(1, Pair), Op(2, "Field.1", "int", 1));
        static NamedPlan Step(string name, string item) => Body(name,
            Arg(1), Arg(2, item), Arg(3), Arg(4),
            Op(5, "Record", Pair, 3, 4), Op(6, "call.Meter.Read", "int", 5),
            Op(7, "Add", "int", 1, 6), Number(8, 0), Op(9, "Truth", "bool", 8),
            Op(10, "IterationResult", "iteration.int", 9, 7));

        // Two different operations share the same step. Counts can be zero
        // while the byte and text sites always admit two visits.
        static NamedPlan Site(string name, string operation, Activity source, int amount) =>
            Body(name, Arg(1), Number(2, 0), Number(3, amount),
                Op(4, "Div", "int", 3, 2), Op(5, "Div", "int", 3, 1),
                Op(6, "Record", Pair, 4, 5),
                Op(7, "Field.0", "int", 6), Op(8, "Field.1", "int", 6),
                source, Op(10, operation, "int", 9, 3, 7, 8));
        var count = Site("Counted", "Iterate.Meter.Add", Op(9, "Copy", "int", 1), 6);
        var bytes = Site("Octets", "IterateBytes.Meter.Add",
            new(9, Form.Constant, "Bytes", "bytes", [], [], []) { Bytes = new ByteConstant([0, 255]) }, 10);
        var text = Site("Letters", "IterateText.Meter.AddLetter",
            new(9, Form.Constant, "Text", "text", [], [], []) { Text = "A🚉" }, 12);

        // Both owned parameters survive even when the step reads neither.
        var reset = Body("Reset", Arg(1), Arg(2), Number(3, 0), Op(4, "Truth", "bool", 3),
            Number(5, 42), Op(6, "IterationResult", "iteration.int", 4, 5));
        var plain = Body("Plain", Arg(1), Number(2, 6), Op(3, "Div", "int", 2, 1),
            Op(4, "Iterate.Meter.Reset", "int", 1, 3));
        var inspect = Body("Inspect", Arg(1), Number(2, 1), Op(3, "Div", "int", 2, 1),
            Op(4, "Record", Pair, 3, 2), Op(5, "Field.0", "int", 4));

        void Probe(LinkedEntry linked, int input, object expected, int visits, bool specialized, int limit = 8)
        {
            var entry = new EntryRunner(linked, (_, _) => throw new Exception("Unexpected host"));
            foreach (bool prepared in new[] { false, true })
            {
                int seen = 0;
                var budget = new IterationOptions(limit, e => { if (e.Phase == IterationPhase.Visit) seen++; });
                object value;
                try { value = prepared ? entry.Run([input], default, budget) : entry.RunChecked([input], default, budget); }
                catch (Exception e) when (e is DivideByZeroException or IterationLimitException)
                { value = e.GetType(); }
                Check(value.Equals(expected) && seen == visits,
                    $"{linked.Entry.Name}({input}) expected {expected} in {visits}, got {value} in {seen}, " +
                    $"prepared={prepared}, specialized={specialized}");
            }
        }

        var divide = typeof(DivideByZeroException);
        foreach (bool expose in new[] { false, true })
        {
            NamedPlan[] roots = expose ? [count, bytes, text, plain, inspect] : [count, bytes, text, plain];
            var package = new EntryPackage([.. roots, read, Step("Add", "int"), Step("AddLetter", "char"), reset],
                [.. roots.Select(d => d.Name)]);
            var original = EntryPackage.Read(package.Write());
            var wire = GiveSpecialization.Apply(original).Write();
            var reduced = EntryPackage.Read(wire);
            Check(wire.SequenceEqual(GiveSpecialization.Apply(reduced).Write()), "Capture pruning changed twice");
            foreach (var model in new[] { original, reduced })
            {
                var entries = model.Link(model.Exports, []);
                void Expect(string name, int n, object expected, int visits, int limit = 8) =>
                    Probe(entries["Meter." + name], n, expected, visits, model == reduced, limit);
                Expect("Counted", 0, 6, 0);
                Expect("Counted", 3, 12, 3);
                Expect("Octets", 2, 20, 2);
                Expect("Letters", 3, 20, 2);
                Expect("Octets", 0, divide, 1);
                Expect("Letters", 0, divide, 1);
                Expect("Octets", 0, typeof(IterationLimitException), 0, 0);
                Expect("Plain", 0, divide, 0);
                Expect("Plain", -2, -3, 0);
                Expect("Plain", 2, 42, 2);
                if (expose)
                {
                    Expect("Inspect", 0, divide, 0);
                    Expect("Inspect", 1, 1, 0);
                }
            }

            foreach (var root in roots.Where(r => r != inspect))
            {
                var site = reduced.Analyze(root.Name).Plan.Steps.Single(s => Iteration.StepName(s.Activity.Name) != null).Activity;
                int expected = root == plain ? 2 : expose ? 4 : 3;
                Check(site.Inputs.Length == expected, $"{root.Name} expected {expected} loop inputs, got {site.Inputs.Length}");
            }
        }

        // The compiler projects the entire record when it passes it to Read.
        // The second carried local owes its original failure only on demand.
        var carry = new GivePackage([new SourceText("""
            namespace Carry;
            private record Rate { int spare; int delta; }
            private int Read(Rate rate) { return rate.delta; }
            public int main(int n) {
                var rate = Rate(1/0, 3);
                var total = 0;
                var pending = 9/n;
                for (var i=0; i<2; i++) {
                    total = total + Read(rate);
                    pending = pending + 1;
                }
                return if (n<=0) { pending } else { total };
            }
            """, "Carry.gv")]).Model;
        const string main = "Carry.main";
        foreach (bool specialized in new[] { false, true })
        {
            var model = EntryPackage.Read((specialized ? GiveSpecialization.Apply(carry) : carry).Write());
            var site = model.Analyze(main).Plan.Steps.Single(s => Iteration.StepName(s.Activity.Name) != null).Activity;
            Check(site.Type == "locals.int.int" && site.Inputs.Length == (specialized ? 3 : 4),
                "Expected two carried fields and only the live capture after specialization");
            var linked = model.Link([main], [])[main];
            Probe(linked, -1, -7, 2, specialized);
            Probe(linked, 0, divide, 2, specialized);
            Probe(linked, 1, 6, 2, specialized);
        }
        return checks;
    }
}
