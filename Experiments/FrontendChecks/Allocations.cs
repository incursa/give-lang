// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static partial class FrontendChecks
{
    // Single-thread, warmed comparisons. Allocation is not a latency or live-memory measure.
    public static void Allocations()
    {
        string source = ManyFunctions();
        var first = Read(source, "Many.gv");
        int start = source.IndexOf("50;", StringComparison.Ordinal);
        TextChange[] edit = [new(new(start, 2), "50000")];
        string final = source.Remove(start, 2).Insert(start, "50000");
        TextChange[] replace = [new(new(0, source.Length), final)];
        var changed = first.WithChanges(edit);
        var fresh = Read(final, "Many.gv");
        SameSyntax(changed, fresh);
        SameSyntax(first.WithChanges(replace), fresh);
        Console.WriteLine($"Shared functions: {Shared(first, changed)} of {first.Root.Functions.Length}");
        int expected = fresh.Root.Functions[90].Span.Start;
        Measure("Range", () => first.WithChanges(edit).Root.Functions[90].Span.Start, expected);
        Measure("Replacement", () => first.WithChanges(replace).Root.Functions[90].Span.Start, expected);
        Measure("Fresh", () => Read(final, "Many.gv").Root.Functions[90].Span.Start, expected);

        var compilation = new GiveCompilation([first]);
        var call = Use(first, "M90");
        var held = compilation.GetSemanticModel(first);
        int definition = first.Root.Functions[90].Name.Span.Start;
        Measure("Held view", () => held.GetCall(call)!.Symbol!.Declaration.Name.Span.Start, definition);
        Measure("Compilation lookup", () => compilation.GetSemanticModel(first).GetCall(call)!.Symbol!.Declaration.Name.Span.Start,
            definition);
        Measure("Released view", () =>
        {
            compilation.ReleaseSemanticModels();
            return compilation.GetSemanticModel(first).GetCall(call)!.Symbol!.Declaration.Name.Span.Start;
        }, definition);
    }

    private static void Measure(string label, Func<int> action, int expected)
    {
        const int count = 32;
        for (int i = 0; i < 3; i++) Check(action() == expected, label);
        for (int batch = 0; batch < 2; batch++)
        {
            long total = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++) total += action();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(total == (long)expected * count, label);
            Console.WriteLine($"{label}, batch {batch + 1}: {bytes} bytes / {count} requests");
        }
    }
}
