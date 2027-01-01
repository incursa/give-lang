// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

enum Operation { Acquire, Renew, Release }
readonly record struct Request(Operation Operation, int Present, int SameOwner, long Expires,
    long Fence, long Now, long Duration);
readonly record struct Decision(bool Accepted, bool Present, long Expires, long Fence);

sealed class LeasePolicy
{
    private readonly ScalarPlan plan;

    public LeasePolicy()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Lease.gv"));
        var result = DataCompiler.BindGive(SyntaxTree.ParseText(source)).Plan();
        if (!result.Diagnostics.IsEmpty || result.Scalar is not { } scalar)
            throw new InvalidDataException(string.Join("\n", result.Diagnostics));
        plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
    }

    public Decision Decide(Request request, bool allChecks = false)
    {
        var input = new PublishedRecord("Request", new Dictionary<string, object>
        {
            ["operation"] = (int)request.Operation,
            ["present"] = request.Present,
            ["sameOwner"] = request.SameOwner,
            ["expires"] = request.Expires,
            ["fence"] = request.Fence,
            ["now"] = request.Now,
            ["duration"] = request.Duration
        });
        var output = (PublishedRecord)(allChecks
            ? ScalarRunner.RunChecked(plan, input)
            : ScalarRunner.Run(plan, input));
        var fields = output.Fields;
        return new Decision(Flag(fields["accepted"]), Flag(fields["present"]),
            (long)fields["expires"], (long)fields["fence"]);
    }

    private static bool Flag(object value) => value switch
    {
        0 => false, 1 => true, _ => throw new InvalidDataException("Expected a Give flag.")
    };
}
