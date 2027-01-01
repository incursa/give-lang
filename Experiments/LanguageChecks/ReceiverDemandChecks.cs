// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// Freeze the observed v3 obligation and the explicitly written design
// alternative separately. A new compiler policy needs its own profile.
internal static class ReceiverDemandChecks
{
    public static void Test()
    {
        string before = File.ReadAllText("examples/receivers/First.gv");
        string alternative = File.ReadAllText("examples/receivers/Checked.gv");
        int count = 0;
        void Compare(string source, int n, object expected)
        {
            var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Pair.gv")));
            if (analysis.Scalar is not { } scalar)
                throw new Exception(string.Join(" ", analysis.Diagnostics));
            scalar = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var app = EntryPackage.Read(new GivePackage([new(source)]).Model.Write());
            var entry = new EntryRunner(app.Link(["Example.main"], [])["Example.main"], (_, _) => throw new Exception());
            foreach (var run in new Func<object>[]
            {
                () => ScalarRunner.RunChecked(scalar, n), () => ScalarRunner.Run(scalar, n),
                () => entry.RunChecked([n]), () => entry.Run([n])
            })
            {
                object actual;
                try { actual = run(); }
                catch (Exception e) when (e is ContractException or DivideByZeroException or OverflowException)
                {
                    actual = e.GetType();
                }
                if (!expected.Equals(actual)) throw new Exception($"Expected {expected}, got {actual} for {n}\n{source}");
            }
            count++;
        }
        static string Edit(string source, string anchor, string replacement)
        {
            int start = source.IndexOf(anchor, StringComparison.Ordinal);
            if (start < 0 || start != source.LastIndexOf(anchor, StringComparison.Ordinal))
                throw new Exception($"Expected one occurrence of {anchor} in the receiver example.");
            return source.Replace(anchor, replacement, StringComparison.Ordinal);
        }

        string Original(string expression) => Edit(before, "return First(pair);", $"return {expression};");
        string Candidate(string expression) =>
            Edit(alternative, "return Get(pair) + Get(changed);", $"return {expression};");

        foreach (string expression in new[] { "pair.first", "First(pair)", "pair.Get()", "pair.Tag()" })
        {
            Compare(Original(expression), 1, expression.EndsWith("()") ? typeof(DivideByZeroException) : 1);
            Compare(Original(expression), 0, typeof(ContractException));
        }
        Compare(Edit(Original("pair.first"), "first > 0", "spare > 0"), 1, typeof(DivideByZeroException));
        Compare(alternative, 1, 9);
        Compare(alternative, int.MaxValue, typeof(OverflowException));
        Compare(Candidate("Get(pair)"), 1, 1);
        Compare(Candidate("Tag(pair)"), 1, 7);
        Compare(Candidate("Tag(pair)"), 0, typeof(ContractException));
        Compare(Candidate("Get(changed)"), 0, typeof(ContractException));
        Compare(Edit(Candidate("Get(changed)"), "WithFirst(pair, 8)", "WithFirst(pair, 0)"), 1, typeof(ContractException));
        Compare(Edit(Candidate("Tag(pair)"), "first > 0", "spare > 0"), 1, typeof(DivideByZeroException));
        Compare(Candidate("Tag(if (n) { pair } else { Make(2, 1/0) })"), 0, 7);
        Compare(Edit(Candidate("Get(changed)"), "public int main", "public serial int main"),
            1, typeof(DivideByZeroException));
        Console.WriteLine($"PASS {count} receiver cases on scalar and retained checked and guided paths");
    }
}
