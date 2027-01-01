// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

/// <summary>Source-free controls for the two checked array-length gates.</summary>
internal static class ArrayLengthCilChecks
{
    private delegate int Kernel(long[] input, out long result);

    internal static int Run()
    {
        const int max = ColumnOperation.MaxCount;
        int assertions = 0;
        static ScalarPlan Bound(string name, int bound, bool argumentFirst = true)
        {
            var argument = new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0);
            var literal = new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: bound);
            var apply = new Activity(3, Form.Apply, name, "int", argumentFirst ? [1, 2] : [2, 1], [], []);
            return new ScalarPlan(Plan.Create([argument, literal, apply], 3));
        }

        void Check(ScalarPlan plan, long input, int error, long result)
        {
            var bytes = Cil.EmitNumeric(plan);
            if (!bytes.AsSpan().SequenceEqual(Cil.EmitNumeric(plan)))
                throw new Exception("Array length CIL image changed between emissions.");
            var run = Assembly.Load(bytes).GetType("Give.Generated.Numeric")!
                .GetMethod("Run")!.CreateDelegate<Kernel>();
            int actual = run([input], out long value);
            if (actual != error || value != result)
                throw new Exception($"Array length CIL ({input}): ({actual},{value}) != ({error},{result}).");
            if (input is >= int.MinValue and <= int.MaxValue)
            {
                (int Code, long Value) Reference()
                {
                    try { return (0, (int)ScalarRunner.RunChecked(plan, (int)input)); }
                    catch (DivideByZeroException) { return (2, 0); }
                    catch (ArgumentOutOfRangeException) { return (3, 0); }
                    catch (InvalidDataException) { return (5, 0); }
                }
                if (Reference() != (actual, value))
                    throw new Exception($"Array length CIL and checked interpreter disagree at {input}.");
            }
            assertions++;
        }

        var append = Bound("CountAppend", max);
        var replace = Bound("CountReplace", 0);
        if (append.Version != ScalarPlan.LengthSchema || replace.Version != ScalarPlan.LengthSchema ||
            ScalarPlan.Read(Encoding.UTF8.GetBytes(append.Write())).Version != ScalarPlan.LengthSchema)
            throw new Exception("Array length profile did not survive a checked round trip.");
        var legacy = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Apply, "Copy", "int", [1], [], [])
        ], 2));
        if (legacy.Version != ScalarPlan.Schema)
            throw new Exception("An unrelated checked graph changed its profile.");
        Check(append, 0, 0, 1);
        Check(append, max - 1, 0, max);
        Check(append, max, 5, 0);
        Check(append, -1, 5, 0);
        Check(append, int.MinValue - 1L, 5, 0); // ABI rejects the cell before execution.
        Check(Bound("CountAppend", 0), 0, 5, 0);
        Check(Bound("CountAppend", max + 1), 0, 5, 0);
        Check(replace, 1, 0, 1);
        Check(replace, 0, 3, 0);
        Check(replace, -1, 5, 0);
        Check(replace, max + 1, 5, 0);
        Check(Bound("CountReplace", max, false), max - 1, 0, max);
        Check(Bound("CountReplace", max, false), max, 3, 0);
        Check(Bound("CountReplace", max, false), -1, 3, 0);

        // The left operand faults before the right one is demanded. A failed
        // visit may not publish the nominal length, even if it was in range.
        var firstFailure = new ScalarPlan(Plan.Create([
            new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
            new(2, Form.Constant, "Const", "int", [], [], [], Literal: 0),
            new(3, Form.Apply, "Div", "int", [1, 2], [], []),
            new(4, Form.Constant, "Const", "int", [], [], [], Literal: max + 1),
            new(5, Form.Apply, "CountAppend", "int", [3, 4], [], [])
        ], 5));
        Check(firstFailure, 1, 2, 0);

        // Dormant malformed checked operations still fail at model admission.
        try
        {
            _ = new ScalarPlan(Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Apply, "CountAppend", "int", [1], [], [])
            ], 1));
            throw new Exception("A dormant ill-typed length gate was admitted.");
        }
        catch (InvalidDataException) { assertions++; }
        return assertions;
    }
}
