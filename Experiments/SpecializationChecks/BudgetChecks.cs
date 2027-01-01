// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class BudgetChecks
{
    private static NamedPlan Body(string name, params Activity[] steps) =>
        new("Boxes." + name, Plan.Create([.. steps], steps.Length));
    private static Activity Num(int id, int n) => new(id, Form.Constant, "Const", "int", [], [], [], Literal: n);
    private static Activity Arg(int id) => new(id, Form.Argument, "Parameter", "int", [], [], [], Literal: id - 1);
    private static Activity Op(int id, string name, params int[] inputs) =>
        new(id, Form.Apply, name, "int", [.. inputs], [], []);
    private static Activity Pick(int id, int test, int yes, int no) =>
        new(id, Form.Select, "Select", "int", [test, yes, no], [], []);

    public static int Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            checks++;
        }

        // The last call sees a different input. If a limit keeps it from
        // being visited, no evidence from the preceding calls may escape.
        var choose = Body("Choose", Arg(1), Num(2, 10), Num(3, 4), Pick(4, 1, 2, 3));
        foreach (bool duplicate in new[] { false, true })
        {
            int depth = duplicate ? 18 : 140;
            var definitions = ImmutableArray.CreateBuilder<NamedPlan>();
            definitions.Add(choose);
            for (int i = 0; i < depth; ++i)
            {
                string call = "call.Boxes." + (i == 0 ? "Choose" : $"L{i - 1}");
                // In the diamond both sites are admitted. The runtime asks
                // only for the selected child. No large tree is executed.
                definitions.Add(duplicate
                    ? Body($"L{i}", Arg(1), Arg(2), Op(3, call, i == 0 ? [1] : [1, 2]),
                        Op(4, call, i == 0 ? [1] : [1, 2]), Pick(5, 2, 3, 4))
                    : Body($"L{i}", Arg(1), Op(2, call, 1)));
            }
            definitions.Add(Body("Go", Arg(1), Num(2, 1), Num(3, 0),
                Op(4, "call.Boxes.Choose", 2),
                Op(5, $"call.Boxes.L{depth - 1}", duplicate ? [3, 1] : [3]), Op(6, "Add", 4, 5)));
            var model = new EntryPackage(definitions.ToImmutable(), ["Boxes.Go"]);
            var reload = EntryPackage.Read(GiveSpecialization.Apply(model).Write());
            Check(reload.Definitions.Single(d => d.Name == "Boxes.Choose").Plan.Steps.Length == 4, "Partial fact");
            Check(reload.Write().SequenceEqual(GiveSpecialization.Apply(reload).Write()), "Budget drift");
            var linked = reload.Link(reload.Exports, [])["Boxes.Go"];
            var run = new EntryRunner(linked, (_, _) => throw new Exception("unexpected host"));
            foreach (int input in new[] { 0, 1, int.MinValue })
                Check(run.RunChecked([input]).Equals(14) && run.Run([input]).Equals(14), "Wrong budget fallback");
        }

        // Ordinary checked arithmetic is the folding oracle. A fault cannot
        // be turned into a branch decision, including a nonzero guard.
        foreach (string name in new[] { "Add", "Mul", "Div", "Mod", "Sub", "Less" })
        foreach (var (x, y) in new[] { (int.MinValue, -1), (int.MaxValue, 1), (18, 0), (-7, 3), (0, 0) })
        {
            var go = Body("Go", Num(1, x), Num(2, y), Op(3, name, 1, 2), Num(4, 5), Num(5, -1), Pick(6, 3, 4, 5));
            var model = new EntryPackage([go], ["Boxes.Go"]);
            var candidate = EntryPackage.Read(GiveSpecialization.Apply(model).Write());
            object Run(EntryPackage p, bool guided)
            {
                var r = new EntryRunner(p.Link(p.Exports, [])["Boxes.Go"], (_, _) => throw new Exception("host"));
                try { return guided ? r.Run([]) : r.RunChecked([]); }
                catch (ArithmeticException e) when (ScalarRunner.Classify(e) is { } failure) { return failure; }
            }
            object expected = Run(model, false);
            Check(Run(candidate, false).Equals(expected) && Run(candidate, true).Equals(expected), name);
            Check(candidate.Definitions[0].Plan.Steps.Length == (expected is int ? 1 : 6), "Arithmetic coverage");
        }
        return checks;
    }
}
