// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;

internal static partial class TypedChecks
{
    // Reuse only the operations common to the closed CLR text library and
    // the retained entry. Verify the re-planned graph before comparing it.
    private static MethodInfo? TextLibrary(EntrySummary entry)
    {
        var plan = entry.Plan;
        if (!entry.Dependencies.IsEmpty || entry.Inputs.Length != 1 ||
            !plan.Steps.All(step => Common(step.Activity))) return null;
        static bool Common(Activity a) => a.Type is "text" or "bytes" or "lines" or "int" &&
            (a.Name is "Parameter" or "Const" or "Count" or "Length" or "ByteCount" or "ParseInt" or "FormatInt" ||
             TextCatalog.Find(a.Name) != null);
        static TextKind Kind(string port) => LibraryTypes.Supported.Single(kind =>
            kind.ToString().Equals(port, StringComparison.OrdinalIgnoreCase));
        var nodes = plan.Steps.Select(step =>
        {
            var a = step.Activity;
            return new DataNode(a.Id, a.Name, Kind(a.Type), a.Inputs, default)
                { Literal = a.Literal, After = a.After, Guards = a.Guards };
        });
        var function = new LibraryFunction("Run", ["input"], [Kind(entry.Inputs[0])], Kind(entry.Output),
            new([.. nodes], plan.Result));
        string Wire(Plan body) => PlanDocument.Write([new(entry.Name, body)]);
        if (Wire(LibraryPlanning.Create(function)) != Wire(plan))
            throw new Exception($"CIL text plan changed the model for {entry.Name}.");
        var image = Cil.Emit("BrowserTextChecks", "Sample.Exports", [function]);
        return Assembly.Load(image).GetType("Sample.Exports", throwOnError: true)!.GetMethod("Run")!;
    }

    private static void CompareTextLibrary(MethodInfo method, string name, object[] args, int status, object? expected)
    {
        object? value = null;
        int code = 0;
        try { value = method.Invoke(null, args); }
        catch (TargetInvocationException e) when (e.InnerException is { } cause &&
            ScalarRunner.Classify(cause) is { } failure)
        {
            code = (int)failure + 1;
        }
        bool same = value is byte[] bytes && expected is byte[] other
            ? bytes.AsSpan().SequenceEqual(other) : Equals(value, expected);
        if (code != status || !same)
            throw new Exception($"CIL text library disagrees for {name}. CIL status {code}, checked status {status}.");
    }
}
