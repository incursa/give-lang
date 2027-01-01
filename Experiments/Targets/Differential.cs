// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Monad.Targets;

internal static class Differential
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Native(int input);
    private sealed record Batch(byte[] Module, int[] Inputs, int[] Results);

    internal static void Test()
    {
        static string Example(string name) => File.ReadAllText($"examples/typed/{name}.msf");
        void Reject(string source, string? parameter = null)
        {
            try { Kernel.Compile(source, parameter); }
            catch (InvalidDataException) { return; }
            throw new Exception("Backend accepted an unsupported program.");
        }

        Reject(Example("process-order"));
        Reject(Example("contacts"), "employee");
        Reject("serial int main(){var a=1;var b=2;return b;}");
        Reject("int main(){var a=1;if b(a){var n=3;}return a;}");
        Reject("int main(){var a=fail();return a;}");

        var cases = new List<Kernel>
        {
            Kernel.Compile(Example("contacts"), "raw"),
            Kernel.Compile(Example("order-summary"), "parcels"),
            Kernel.Compile(Example("order-summary"), null),
            Kernel.Compile("int main(){var a=2;var b=3;return a;}", "a")
        };
        if (cases.Take(3).Any(k => k.Expected(k.Original) != 21)) throw new Exception("Broken sample.");
        cases.AddRange(Vectors.Generate(20261212, 128).Select(s => Kernel.Compile(s, "input")));
        var wide = "int main(){var input=1;" + string.Concat(Enumerable.Range(0, 255)
            .Select(i => $"var a{i}=add(input,{(i == 0 ? "input" : $"a{i-1}")});")) + "return a254;}";
        cases.Add(Kernel.Compile(wide, "input"));
        Reject(wide.Replace("return a254;", "var more=1;return a254;"));
        var work = Directory.CreateTempSubdirectory("monad-targets-");
        try { Run(cases, work.FullName); }
        finally { work.Delete(true); }
    }

    private static void Run(List<Kernel> cases, string dir)
    {
        var batch = new List<Batch>();
        var ir = new StringBuilder();
        foreach (var k in cases)
        {
            var cil = CilEmitter.Emit(k.Graph, k.Index);
            var wasm = WasmEmitter.Emit(k.Graph, k.Index);
            if (!cil.SequenceEqual(CilEmitter.Emit(k.Graph, k.Index)) ||
                !wasm.SequenceEqual(WasmEmitter.Emit(k.Graph, k.Index))) throw new Exception("Unstable target encoding.");
            ir.Append(LlvmEmitter.Emit(k.Graph, k.Index, batch.Count));
            int[] inputs = [k.Original, int.MinValue, int.MaxValue, -65, -1, 0, 1, 64, 123456789];
            var test = new Batch(wasm, inputs, inputs.Select(k.Expected).ToArray());
            Check(test, Kernel.Load(cil), "CIL", batch.Count);
            batch.Add(test);
        }
        File.WriteAllText(Path.Combine(dir, "cases.json"), JsonSerializer.Serialize(batch));
        File.WriteAllText(Path.Combine(dir, "cases.ll"), ir.ToString());
        Tool(dir, "node", "-e", """
            for (const [i,test] of require('./cases.json').entries()) {
                const module = new WebAssembly.Module(Buffer.from(test.Module,'base64'));
                if (WebAssembly.Module.imports(module).length) throw Error('unexpected imports');
                const {evaluate} = new WebAssembly.Instance(module).exports;
                test.Inputs.forEach((x,j) => {
                    if(evaluate(x) !== test.Results[j]) throw Error('Wasm mismatch on case '+i+' input '+x);
                });
            }
            """);
        foreach (string level in new[] { "-O0", "-O3" })
        {
            string library = Path.Combine(dir, $"native{level}" + (OperatingSystem.IsMacOS() ? ".dylib" : ".so"));
            Tool(dir, "clang", "-Wno-override-module", "-shared", "-fPIC", level, "cases.ll", "-o", library);
            var handle = NativeLibrary.Load(library);
            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    var fn = Marshal.GetDelegateForFunctionPointer<Native>(NativeLibrary.GetExport(handle, $"evaluate{i}"));
                    Check(batch[i], x => fn(x), $"LLVM {level}", i);
                }
            }
            finally { NativeLibrary.Free(handle); }
        }
        Console.WriteLine($"PASS {batch.Count} programs, {batch.Sum(b => b.Inputs.Length)} evaluations each on CIL, Wasm, LLVM -O0 and -O3.");
    }

    private static void Check(Batch batch, Func<int, int> evaluate, string target, int index)
    {
        for (int i = 0; i < batch.Inputs.Length; i++)
            if (evaluate(batch.Inputs[i]) != batch.Results[i])
                throw new Exception($"{target} mismatch on case {index} input {batch.Inputs[i]}.");
    }

    internal static void Tool(string dir, string tool, params string[] args)
    {
        var start = new ProcessStartInfo(tool) { WorkingDirectory = dir, UseShellExecute = false };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var p = Process.Start(start) ?? throw new Exception($"Cannot start {tool}.");
        if (!p.WaitForExit(60000))
        {
            p.Kill(true);
            p.WaitForExit();
            throw new TimeoutException($"{tool} timed out.");
        }
        if (p.ExitCode != 0) throw new Exception($"{tool} failed with code {p.ExitCode}.");
    }
}
