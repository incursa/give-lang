// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.MapExecution;

internal static partial class BlockLifetimeChecks
{
    // A classification step can be large even though only two counters
    // cross the boundary. The stop depends on the classification alone.
    internal static void SavedFields()
    {
        CountedPrefixes();
        DeferredFieldReplay();
        SparseChildren();
        var terms = Enumerable.Range(1, 38).Select(i => $"(row & {i})");
        var subject = new Subject($$"""
            var total=0;
            var count=0;
            for(var row=0;row<n;row++){
                for(var k=0;k<(row&1);k++){
                    total+=row;
                    count++;
                }
                var lower={{string.Join("+", terms.Take(19))}};
                var upper={{string.Join("+", terms.Skip(19))}};
                if(lower+upper<0){break;}
            }
            return total+count;
            """);
        var call = subject.Loop;
        var body = subject.Plan.Functions[Iteration.StepName(call.Name)!];
        var proof = LoopCheckpoints.Analyze(call, body, subject.Plan.Functions);
        Check(proof.Fields.Length == 2 && proof.Root != 0 && body.Steps.Length > 90,
            "expected a large step with two delayed outputs");
        const int rows = 4096;
        const int visits = rows + rows / 2;
        const int expected = (rows / 2) * (rows / 2 + 1);
        foreach (string mode in new[] { "prepared", "scalar", "checked" })
        {
            var options = new IterationOptions(visits);
            var entry = new EntryRunner.ComponentExecution(mode == "checked", default, options, null);
            var session = entry.Session;
            int opened = 0;
            long baseline = GC.GetTotalMemory(true), growth = 0;
            session.Windows.Opened = _ =>
            {
                // Sample after the ordered walk and again while the
                // first projection is asking for preceding results.
                if (++opened == rows || opened == rows + rows / 2)
                    growth = Math.Max(growth, GC.GetTotalMemory(true) - baseline);
            };
            object result = mode == "scalar" ? ScalarRunner.RunWithProof(subject.Plan, rows, null, session)
                : entry.Invoke(subject.Runner, [rows]);
            Console.WriteLine($"{mode}: {body.Steps.Length} operations, {proof.Fields.Length} fields, {opened} windows, {growth} bytes growth");
            Check(result.Equals(expected) && opened >= rows, mode + " lost delayed counters");
            Check(growth < 8 * 1024 * 1024, $"{mode} saved {growth} bytes across {rows} rows");
        }

        // Two fields forward one producer. A third consumes the old
        // values. The failing fourth field is only needed on one edit.
        var alias = new Subject("""
            var left=0;
            var right=1;
            var sum=0;
            var bad=0;
            for(var i=0;i<n;i++){
                sum+=left+right;
                var next=left+1;
                left=next;
                right=next;
                bad+=1/(i-i);
            }
            if(n==4100){return bad;}
            return left+right+sum;
            """);
        var shared = alias.Loop;
        var step = alias.Plan.Functions[Iteration.StepName(shared.Name)!];
        var repeated = LoopCheckpoints.Analyze(shared, step, alias.Plan.Functions);
        Check(repeated.Fields.Distinct().Count() < repeated.Fields.Length,
            "missing shared producer in the saved state");
        foreach (int n in new[] { 4096, 4097, 5123 })
            VerifyVisits(alias, n, n, n * (n + 1) + 1, observe: true);
        VerifyVisits(alias, 4100, 4100, ScalarFailure.DivisionByZero, observe: true);

        // The compact slot is unrelated to the original activity id.
        // Recover an Int64 beyond Int32 range before narrowing the result.
        var wide = new Subject("""
            var start=(long)2147483647;
            var position=start;
            var lines=0;
            for(var i=0;i<n;i++){
                position=position+(long)2;
                lines++;
            }
            return (int)(position-start)+lines;
            """);
        VerifyVisits(wide, 4097, 4097, 3 * 4097, observe: true);
        Console.WriteLine("PASS large step, shared outputs, delayed faults and mixed integer widths");
    }
}
