// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;
using Monad.ModelLanguage;

internal static class AutomaticPartitions
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Automatic partition: " + detail);
    }

    private static void Execute(PartitionCase test, EntryPackage package)
    {
        string entry = package.Exports.Single();
        foreach (var candidate in new[] { package, GiveSpecialization.Apply(package) })
        {
            var restored = EntryPackage.Read(candidate.Write());
            var runner = new EntryRunner(restored.Link([entry], [])[entry], (_, _) => throw new Exception());
            test.Verify(n => runner.Run([n]));
            test.Verify(n => runner.RunChecked([n]));
        }
    }

    // The compiler and the independent fixture choose different cut points.
    // Each must preserve the same checked result and first overflow.
    public static void Run()
    {
        foreach (var test in PartitionCase.Cases)
        {
            var direct = PartitionChecks.Build(test, true, out _);
            // Even the unused division requires the owned profile.
            try
            {
                _ = new CheckedModel(direct);
                throw new Exception("The numeric profile admitted a dormant division.");
            }
            catch (InvalidDataException) { }
            var model = new CheckedModel(direct, ModelProfile.OwnedEntries);
            var listing = ModelText.Read(ModelText.Write(model), model.Profile);
            var compact = CompactModel.Read(CompactModel.Write(listing), model.Profile);
            var bytes = direct.Write();
            Check(bytes.SequenceEqual(listing.Package.Write()) && bytes.SequenceEqual(compact.Package.Write()),
                "independent model changed");
            Execute(test, compact.Package);
            Compile(test);
        }
        Console.WriteLine("PASS automatic and independent partitions, exact UTF-16 sites, rejected swaps, text, compact and specialization");
    }

    private static void Compile(PartitionCase test)
    {
        // Identical additions at distinct UTF-16 positions. Include a surrogate
        // pair and CRLF before the first activity so byte offsets cannot pass.
        var source = new StringBuilder("// \U0001F4E6\r\nint main(int n) { var x = n; if (n > 0) {\r\n");
        var expected = new List<(int Start, string Expression)>();
        for (int i = 0; i < test.Increments; i++)
        {
            source.Append("  x = ");
            expected.Add((source.Length, "x + 1"));
            source.Append("x + 1;\r\n");
        }
        source.Append("} return ");
        if (test.FinalAdd) expected.Add((source.Length, "x + n"));
        string text = source.Append(test.FinalAdd ? "x + n; }" : "x; }").ToString();
        var tree = SyntaxTree.ParseGiveText(new SourceText(text, "Counter.gv"));
        var result = DataCompiler.ObserveApplication(tree, out var sites);
        Check(result.Diagnostics.IsEmpty, $"{test.Size} slots, {string.Join("\n", result.Diagnostics)}");
        if (test.Size <= Plan.MaxActivities)
        {
            var scalar = result.Scalar ?? throw new Exception("Expected an unsplit scalar.");
            Check(scalar.Body.Steps.Length == test.Size, "premature split");
            var restored = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            test.Verify(n => ScalarRunner.Run(restored, n));
            test.Verify(n => ScalarRunner.RunChecked(restored, n));
            return;
        }
        var transform = result.Transform ?? throw new Exception("Expected retained calls.");
        var bytes = transform.Write();
        var read = TransformPlan.Read(bytes);
        Check(bytes.SequenceEqual(read.Write()), "changed split body or occurrence identity");
        Check(read.Package.Definitions.Length > 1, "missing generated parts");
        var mapped = new Dictionary<(string Body, int Slot), TextSpan>();
        foreach (var part in transform.Package.Definitions)
        {
            var spans = sites.For(part.Plan);
            var copy = read.Package.Definitions.Single(d => d.Name == part.Name).Plan;
            Check(spans.Count == part.Plan.Steps.Length && spans.Count <= Plan.MaxActivities, "wrong span count");
            Check(sites.For(copy).Count == 0, "a new plan inherited stale source associations");
            foreach (var step in copy.Steps)
            {
                var op = step.Activity;
                var span = spans[op.Id - 1];
                if (op.Name == "Add") mapped.Add((part.Name, op.Id), span);
                else if (op.Form == Form.Argument || op.Name.StartsWith("call.", StringComparison.Ordinal))
                    Check(span == default, $"invented origin at {part.Name}/{op.Id}");
            }
        }
        CheckOccurrences(read, text, expected, mapped);
        Execute(test, read.Package);
    }

    private static void CheckOccurrences(TransformPlan model, string text,
        IReadOnlyList<(int Start, string Expression)> expected, Dictionary<(string Body, int Slot), TextSpan> mapped)
    {
        // Each generated call replaces a contiguous part of this chain.
        // Recover its order from the model alone, before consulting any spans.
        var bodies = model.Package.Definitions.ToDictionary(d => d.Name, d => d.Plan);
        var order = new List<(string Body, int Slot)>();
        void Visit(string name)
        {
            foreach (var step in bodies[name].Steps)
            {
                var op = step.Activity;
                if (op.Name == "Add") order.Add((name, op.Id));
                else if (op.Name.StartsWith("call.", StringComparison.Ordinal)) Visit(op.Name[5..]);
            }
        }
        Visit(model.Name);
        Check(order.Count == expected.Count && mapped.Count == expected.Count, "missing or extra source occurrences");

        int FirstMismatch(Dictionary<(string Body, int Slot), TextSpan> sites)
        {
            for (int i = 0; i < order.Count; ++i)
            {
                var span = sites[order[i]];
                var (start, expression) = expected[i];
                if (span.Start != start || span.Length != expression.Length ||
                    text.Substring(span.Start, span.Length) != expression) return i;
            }
            return -1;
        }

        int wrong = FirstMismatch(mapped);
        if (wrong >= 0)
            throw new Exception($"Wrong source at {order[wrong].Body}/{order[wrong].Slot}, " +
                $"expected offset {expected[wrong].Start}, got {mapped[order[wrong]].Start}.");

        // The text and the set of offsets still match after a swap. Only
        // the association between each occurrence and its slot is wrong.
        void RejectSwap(int first)
        {
            Check(expected[first].Expression == "x + 1" && expected[first + 1].Expression == "x + 1",
                "swap requires two identical increments");
            var left = order[first];
            var right = order[first + 1];
            var swapped = new Dictionary<(string Body, int Slot), TextSpan>(mapped);
            (swapped[left], swapped[right]) = (swapped[right], swapped[left]);
            Check(FirstMismatch(swapped) == first, $"accepted swapped x + 1 sites at {left} and {right}");
        }
        RejectSwap(0);
        if (expected.Count > Plan.MaxActivities)
        {
            int cut = order.FindIndex(site => site.Body != order[0].Body);
            Check(cut > 0, "expected increments in multiple bodies");
            RejectSwap(cut - 1);
        }
    }
}
