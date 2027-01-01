// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using Monad.Compiler;

namespace Monad.LiveChoice;

internal static class Program
{
    private static Flow Compile(string path)
    {
        var tree = SyntaxTree.ParseText(File.ReadAllText(path), path);
        var emission = new Compilation(tree).Emit();
        if (!emission.Success)
            throw new InvalidDataException(string.Join("\n", emission.Diagnostics.Select(tree.SourceText.Format)));
        Verifier.Verify(emission.Graph!);
        return emission.Graph!;
    }

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--test"] or ["--test", _] or ["--test", _, _])
            {
                await Tests.Run(args.Length >= 2 ? Compile(args[1]) : null,
                    args.Length == 3 ? Compile(args[2]) : null).WaitAsync(TimeSpan.FromSeconds(30));
                return 0;
            }
            if (args.Length is < 1 or > 2)
                throw new ArgumentException("Usage: LiveChoice FILE.msf [INT|fail] or LiveChoice --test [branch-return.msf [branch-consumer.msf]]");
            int? reply = args.Length == 1 ? 0 : args[1] == "fail" ? null :
                int.Parse(args[1], CultureInfo.InvariantCulture);

            var graph = Compile(args[0]);
            var gate = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new ConcurrentQueue<string>();
            async Task<int> Read(Node node)
            {
                started.Enqueue(node.Id);
                return await gate.Task ?? throw new IOException("host read failed");
            }

            var run = Execution.StartVerified(graph, Read);
            var early = run.Result.IsCompletedSuccessfully ? Display(await run.Result) : "pending";
            Console.WriteLine($"Held reads [{string.Join(", ", started)}], result {early}, drain " +
                (run.Drained.IsCompleted ? "complete" : "pending"));
            gate.SetResult(reply);
            var result = await run.Result;
            var drain = await run.Drained;
            Console.WriteLine($"Released host with {reply?.ToString(CultureInfo.InvariantCulture) ?? "failure"}, " +
                $"result {Display(result)}, drained {drain.Nodes.Count} nodes, success={drain.Success}");
            foreach (var failure in drain.Failures) Console.WriteLine($"Failed {failure.Id}: {failure.Error}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static string Display(Outcome result) =>
        result.Value?.ToString(CultureInfo.InvariantCulture) ?? result.State.ToString();
}
