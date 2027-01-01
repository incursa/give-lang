// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

internal static partial class TypedChecks
{
    // An acyclic application can still have a very deep demand path.
    // Keep each routine small enough for the ordinary verified plan.
    private static EntryPackage CallChain(bool observe)
    {
        const int count = 72;
        const int additions = 144;
        static string Name(int n) => n == 0 ? BrowserEntry : "Sample.Invoke" + n;
        var parts = new List<NamedPlan>();
        for (int i = 0; i < count; i++)
        {
            var steps = new List<Activity>
            {
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Constant, "Const", "int", [], [], [], Literal: 1),
            };
            if (i + 1 == count)
                steps.Add(new(3, Form.Apply, "Div", "int", [2, 1], [], []));
            else
                steps.Add(new(3, Form.Apply, "call." + Name(i + 1), "int", [1], [], []));
            for (int j = 0; j < additions; j++)
                steps.Add(new(steps.Count + 1, Form.Apply, "Add", "int", [steps.Count, 2], [], []));
            if (observe && i == 0)
                steps.Add(new(steps.Count + 1, Form.Apply, "Recover", "int", [steps.Count, 1], [], []));
            parts.Add(new(Name(i), Plan.Create([.. steps], steps.Count)));
        }
        return new([.. parts], [BrowserEntry]);
    }
}
