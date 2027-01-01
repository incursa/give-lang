// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class RecordCilChecks
{
    private static void ExtendedLayouts()
    {
        // Reuse the declared CLR type for input and output. A failure in
        // the last field must clear the entire previous value, even beyond
        // the original layout boundary.
        foreach (int width in new[] { 64, 65, 128, Plan.MaxActivities })
        {
            string row = "record.Row" + string.Concat(Enumerable.Range(0, width).Select(i => $".x{i}.int"));
            // A wide layout need not have an activity per leaf. Project
            // the first and last fields and reuse the first in the result.
            Activity[] steps = [
                new(1, Form.Argument, "Parameter", row, [], [], [], Literal: 0),
                new(2, Form.Apply, "Field.0", "int", [1], [], []),
                new(3, Form.Apply, $"Field.{width - 1}", "int", [1], [], []),
                new(4, Form.Constant, "Const", "int", [], [], [], Literal: 1),
                new(5, Form.Apply, "Add", "int", [3,4], [], []),
                new(6, Form.Apply, "PublishRecord", row, [.. Enumerable.Repeat(2, width - 1), 5], [], [])
            ];
            if (width > 64)
                Reject(() => Cil.EmitNumeric(new ScalarPlan(Plan.Create([.. steps[..5]], 5))));
            var kernel = new Kernel(new ScalarPlan(Plan.Create([.. steps], 6)));
            var args = kernel.Run.GetParameters();
            if (args[0].ParameterType != args[1].ParameterType.GetElementType())
                throw new Exception("A repeated nominal record should use one CLR type.");
            PublishedRecord Row(int end, bool repeated = false) => new("Row", Enumerable.Range(0, width).ToDictionary(
                i => $"x{i}", i => (object)(i == width - 1 ? end : repeated ? 11 : i + 11)));
            kernel.Check(Row(-1), 0, Row(0, repeated: true));
            kernel.Check(Row(int.MaxValue), 1);
            kernel.Check(Row(41), 0, Row(42, repeated: true));
        }

        foreach (int depth in new[] { 16, 17, RecordLayout.MaxDepth })
        {
            string layout = "record.Leaf.value.int";
            var sample = Record("Leaf", ("value", 37));
            for (int i = 1; i < depth; i++)
            {
                layout = $"record.Level{i}.child.({layout[7..]})";
                sample = Record($"Level{i}", ("child", sample));
            }
            var kernel = new Kernel(new ScalarPlan(Plan.Create([
                new(1, Form.Argument, "Parameter", layout, [], [], [], Literal: 0),
                new(2, Form.Apply, "Field.0", "int", [1], [], []),
                new(3, Form.Apply, "PublishRecord", layout, [2], [], [])
            ], 3)));
            kernel.Check(sample, 0, sample);
        }
    }
}
