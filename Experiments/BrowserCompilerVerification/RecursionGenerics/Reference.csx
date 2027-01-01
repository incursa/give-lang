// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.RegularExpressions;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

const string entry = "Trial.main";
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var cases = JsonSerializer.Deserialize<Trial[]>(Console.OpenStandardInput(), json)
    ?? throw new InvalidDataException("Expected an array of trials.");
if (args.Length > 1) throw new ArgumentException("Supply at most one Give compiler package.");
var package = args.Length == 1 ? EntryPackage.Read(File.ReadAllBytes(args[0])) : null;
var emit = package == null ? null : Runner(package, "Browser.main");
var locate = package == null ? null : Runner(package, "Playground.ErrorOffset");
foreach (var trial in cases)
{
    try
    {
        var result = emit != null && locate != null ? Compile(trial, emit, locate) : Check(trial);
        Console.WriteLine(JsonSerializer.Serialize(result, json));
    }
    catch (Exception e)
    {
        throw new InvalidOperationException(trial.Name, e);
    }
}

static EntryRunner Runner(EntryPackage package, string name) =>
    new(package.Link([name], [])[name], (_, _) => throw new InvalidOperationException("Unexpected host call"));

static object Compile(Trial trial, EntryRunner emit, EntryRunner locate)
{
    byte[] image = (byte[])emit.Run([trial.Source]);
    int offset = (int)locate.Run([trial.Source]);
    if (!image.SequenceEqual((byte[])emit.RunChecked([trial.Source])) ||
        offset != (int)locate.RunChecked([trial.Source]))
        throw new InvalidDataException("Checked and prepared Give compilation disagree.");
    return new { trial.Name, offset, image };
}

static object Check(Trial trial)
{
    EntryPackage model;
    try
    {
        model = new GivePackage([new SourceText(trial.Source, "Trial.gv")], entries: [entry]).Model;
    }
    catch (InvalidDataException e)
    {
        // Only a located source diagnostic is a refusal. An internal exception,
        // failed model verification or missing entry must fail the check.
        string first = e.Message.Split('\n')[0].TrimEnd();
        var match = Regex.Match(first, @"Trial\.gv\((\d+),(\d+)\).*?error (\w+):");
        if (!match.Success) throw;
        int line = int.Parse(match.Groups[1].Value);
        int column = int.Parse(match.Groups[2].Value);
        var lines = trial.Source.Split('\n');
        if (line < 1 || line > lines.Length || column < 1 || column > lines[line - 1].Length + 1) throw;
        int offset = lines.Take(line - 1).Sum(s => s.Length + 1) + column - 1;
        return new { trial.Name, code = match.Groups[3].Value, offset, first };
    }

    var reopened = EntryPackage.Read(model.Write());
    var runner = Runner(reopened, entry);
    var results = new List<int[]>();
    foreach (var inputs in trial.Inputs)
    {
        object[] values = [.. inputs.Cast<object>()];
        var result = Observe(() => runner.RunChecked(values));
        if (!result.SequenceEqual(Observe(() => runner.Run(values))))
            throw new InvalidDataException("Checked and prepared reference execution disagree.");
        results.Add(result);
    }
    return new { trial.Name, offset = -1, results };
}

static int[] Observe(Func<object> invoke)
{
    try { return [0, (int)invoke()]; }
    catch (OverflowException) { return [1, 0]; }
    catch (DivideByZeroException) { return [2, 0]; }
    catch (ArgumentOutOfRangeException) { return [3, 0]; }
    catch (ContractException) { return [4, 0]; }
}

record Trial(string Name, string Source, int[][] Inputs);
