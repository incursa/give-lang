// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// The seed only sees ordinary Give documents. The generator and each consumer
// are separate compilations, without a pre-existing syntax library.
internal sealed class Seed
{
    private readonly EntryPackage package;
    private readonly Dictionary<string, EntryRunner> runners = new();

    public Seed(IEnumerable<string> paths, params string[] entries)
    {
        // Parse the source set together so the imported stack templates are visible.
        var sources = paths.Select(path => new SourceText(File.ReadAllText(path, new UTF8Encoding(false, true)), path));
        var bytes = new GivePackage([.. sources], entries: [.. entries]).Model.Write();
        package = EntryPackage.Read(bytes);
        if (!bytes.SequenceEqual(package.Write())) throw new InvalidDataException("Unstable model round trip.");
    }

    public EntryRunner Runner(string name)
    {
        if (!runners.TryGetValue(name, out var runner))
        {
            runner = new(package.Link([name], [])[name],
                (_, _) => throw new InvalidOperationException("Unexpected host request."));
            runners.Add(name, runner);
        }
        return runner;
    }

    public string Compare(string name, params object[] input)
    {
        var runner = Runner(name);
        var result = (string)runner.RunChecked(input);
        if (!result.Equals(runner.Run(input))) throw new Exception($"Execution disagreement in {name}.");
        return result;
    }

    public void Refusals(string name, int count, params int[] bounds)
    {
        var runner = Runner(name);
        for (int example = 0; example < count; example++)
        {
            foreach (bool prepared in new[] { false, true })
            {
                try
                {
                    object unexpected = prepared ? runner.Run([example]) : runner.RunChecked([example]);
                    throw new Exception($"{name} case {example} printed '{unexpected}'.");
                }
                catch (ContractException) when (!bounds.Contains(example)) { }
                catch (ArgumentOutOfRangeException) when (bounds.Contains(example)) { }
            }
        }
        Console.WriteLine($"PASS {name}, {count - bounds.Length} contract and {bounds.Length} bounds refusals, checked and prepared.");
    }
}
