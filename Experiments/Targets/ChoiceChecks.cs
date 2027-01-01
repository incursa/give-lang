// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Monad.Targets;

internal static class ChoiceChecks
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate long Native(int first, int state, int payload);
    private sealed record Case(int Number, int State, int Payload, long Result);

    public static void Test()
    {
        string sample = File.ReadAllText("examples/typed/branch-return.msf");
        foreach (var invalid in new[]
        {
            sample.Replace("int main", "serial int main"),
            sample.Replace("number < 10", "second < 10"),
            sample.Replace("check(second)", "check(number)"),
            sample.Replace("return 1;", "var hidden = fail();return 1;"),
            sample.Replace("return validated;", "return second;")
        })
        {
            try { ChoiceKernel.Compile(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Accepted a graph with incompatible decision semantics.");
        }
        int count = 0;
        foreach (var (threshold, fast) in new[] { (10, 1), (0, -1), (-1, 0), (int.MinValue, 42), (int.MaxValue, int.MinValue) })
        {
            var text = sample.Replace("number < 10", $"number < {threshold}").Replace("return 1;", $"return {fast};");
            var kernel = ChoiceKernel.Compile(text);
            var cases = new List<Case>();
            foreach (int number in new[] { int.MinValue, -2, -1, 0, 1, 9, 10, 11, int.MaxValue })
            foreach (int state in new[] { 0, 1, 2 })
            foreach (int payload in new[] { int.MinValue, -1, 0, 7, int.MaxValue })
            {
                // Direct specification, independent of lowering. Non-ready payloads
                // are deliberately varied to catch accidental reads of stale data.
                long expected = number < threshold ? (1L << 32) | unchecked((uint)fast)
                    : state == 0 ? 0 : state == 2 ? 2L << 32 : payload == 0 ? 3L << 32
                    : (1L << 32) | unchecked((uint)payload);
                cases.Add(new(number, state, payload, expected));
                CheckModel(kernel, cases[^1]);
            }
            var dir = Directory.CreateTempSubdirectory("choice-");
            try { Execute(kernel, cases, dir.FullName); }
            finally { dir.Delete(true); }
            count += cases.Count;
        }
        Console.WriteLine($"PASS {count} decision snapshots each on CIL, Wasm, LLVM -O0 and -O3 plus model checks.");
    }

    private static void CheckModel(ChoiceKernel kernel, Case c)
    {
        // For a supplied remote value, substitute a settled literal at its source.
        var functions = kernel.Program.Source!.Functions;
        var source = new Source(functions.Select(f => f.Name != "main" ? f : f with
        {
            Body = f.Body.Select(s => s.Id == "number" ? s with { Value = c.Number } :
                s.Id == "second" && c.State == 1 ? new Step(s.Id, "const", Value: c.Payload) : s).ToArray()
        }).ToArray());
        var graph = Validation.Compile(source);
        string[] faults = c.State == 2 ? ["main/second"] : [];
        var run = c.State == 0 ? Simulator.Pause(graph, [], ["main/second"]) : Simulator.Execute(graph, faults);
        if (c.State != 0 && !Compare.Equal(Reference.Evaluate(source, faults), run.Observation))
            throw new Exception($"Source disagrees for {c}.");
        var result = run.Trace.SingleOrDefault(f => f.Id == graph.Outputs["result"]);
        long tag = result switch
        {
            null => 0,
            { State: "ok" } => (1L << 32) | unchecked((uint)result.Value!.Value),
            _ when run.Observation.Failures.Any(f => f.Error == "validation") => 3L << 32,
            _ => 2L << 32
        };
        if (tag != c.Result || run.Observation.Failures.Any(f => f.Id == "main/second") != (c.State == 2))
            throw new Exception($"Model mismatch for {c}.");
    }

    private static void Execute(ChoiceKernel kernel, List<Case> cases, string dir)
    {
        var poll = Assembly.Load(kernel.Cil()).GetType("Monad.Generated.Decision", true)!
            .GetMethod("Poll")!.CreateDelegate<Func<int, int, int, long>>();
        foreach (var c in cases)
            if (poll(c.Number, c.State, c.Payload) != c.Result) throw new Exception($"CIL failed {c}.");
        File.WriteAllBytes(Path.Combine(dir, "decision.wasm"), ChoiceWasm.Emit(kernel.Threshold, kernel.Fast));
        File.WriteAllText(Path.Combine(dir, "inputs.json"), JsonSerializer.Serialize(cases));
        Differential.Tool(dir, "node", "-e", """
            const m = new WebAssembly.Module(require('fs').readFileSync('decision.wasm'));
            if (WebAssembly.Module.imports(m).length) throw Error("Unexpected Wasm imports");
            const poll = new WebAssembly.Instance(m).exports.poll;
            for (const c of require('./inputs.json'))
                if (poll(c.Number,c.State,c.Payload)!==BigInt(c.Result)) throw Error(JSON.stringify(c));
            """);
        File.WriteAllText(Path.Combine(dir, "decision.ll"), kernel.Ir());
        foreach (string level in new[] { "-O0", "-O3" })
        {
            string library = Path.Combine(dir, "poll" + level + (OperatingSystem.IsMacOS() ? ".dylib" : ".so"));
            Differential.Tool(dir, "clang", "-Wno-override-module", "-shared", "-fPIC", level, "decision.ll", "-o", library);
            var handle = NativeLibrary.Load(library);
            try
            {
                var native = Marshal.GetDelegateForFunctionPointer<Native>(NativeLibrary.GetExport(handle, "poll"));
                foreach (var c in cases)
                    if (native(c.Number, c.State, c.Payload) != c.Result) throw new Exception($"LLVM {level} failed {c}.");
            }
            finally { NativeLibrary.Free(handle); }
        }
    }
}
