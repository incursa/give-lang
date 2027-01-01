// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class Program
{
    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        bool aot = args.Contains("--aot");
        using var native = aot ? new NativeHost() : null;
        var tests = new Dictionary<string, Action>
        {
            ["arithmetic"] = () => Differential.Arithmetic(native),
            ["wide"] = () => Differential.Wide(native),
            ["loops"] = () => Differential.Loops(native),
            ["model"] = () => Differential.Model(native),
            ["bytes"] = () => Differential.Bytes(native),
            ["proofs"] = ProofChecks.Run,
            ["mutations"] = () => Differential.Mutations(native),
            ["permission"] = FailureChecks.Permission,
            ["schedules"] = FailureChecks.Schedules,
            ["layouts"] = ResourceChecks.Layouts,
            ["memory"] = ResourceChecks.Memory,
            ["calls"] = ResourceChecks.Calls,
            ["visits"] = ResourceChecks.Visits,
            ["recovery"] = BoundaryChecks.Recovery,
            ["recording"] = BoundaryChecks.Recording,
            ["solver"] = ProofChecks.Solver,
        };
        var options = args.Where(arg => arg != "--aot").ToArray();
        string[] selected = options switch
        {
            [] => [.. tests.Keys.Where(name => name != "solver")],
            ["--filter", var names] => names.Split(','),
            _ => []
        };
        if (selected.Length == 0 || !selected.All(tests.ContainsKey) || selected.Distinct().Count() != selected.Length)
        {
            Console.Error.WriteLine($"Usage: ExecutionChecks [--aot] [--filter {string.Join(",", tests.Keys)}]");
            Console.Error.WriteLine("The optional solver group requires z3 on PATH. Select it explicitly.");
            return 2;
        }

        int failures = 0;
        foreach (var name in selected)
        {
            try
            {
                tests[name]();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception e)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {e}");
            }
        }
        Console.WriteLine($"{selected.Length - failures} passed, {failures} failed");
        return failures == 0 ? 0 : 1;
    }
}

internal static class Verify
{
    public static void That(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    public static T Throws<T>(Action run, string label) where T : Exception
    {
        try { run(); }
        catch (T failure) { return failure; }
        throw new InvalidOperationException($"{label} did not throw {typeof(T).Name}");
    }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));

    public static ScalarPlan Scalar(string source)
    {
        var analysis = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(new SourceText(source, "Trial.gv")));
        if (analysis.Scalar == null || !analysis.Diagnostics.IsEmpty)
            throw new InvalidOperationException(source + "\n" + string.Join("\n", analysis.Diagnostics));
        return Reopen(analysis.Scalar);
    }

    public static ScalarPlan Reopen(ScalarPlan plan)
    {
        var saved = plan.Write();
        var reopened = ScalarPlan.Read(Encoding.UTF8.GetBytes(saved));
        That(reopened.Write() == saved, "Scalar round trip changed the model");
        return reopened;
    }

    public static EntryRunner Entry(string code) =>
        Entry(new GivePackage([new SourceText("namespace Trial; " + code, "Trial.gv")]).Model);

    public static EntryRunner Entry(EntryPackage model)
    {
        const string name = "Trial.main";
        var bytes = model.Write();
        var reopened = EntryPackage.Read(bytes);
        That(bytes.SequenceEqual(reopened.Write()), "Entry round trip changed the model");
        return new(reopened.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host call"));
    }
}
