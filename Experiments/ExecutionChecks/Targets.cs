// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection;
using Monad.Computation;
using Monad.Library;
using static Verify;
using static TestProcess;

internal static class Targets
{
    private delegate int Run(long[] input, out long value);

    public static void Compare(ScalarPlan plan, IReadOnlyList<Example> cases, NativeHost? native)
    {
        var cil = Cil.EmitNumeric(plan);
        var wasm = NumericWasm.Emit(plan);
        That(cil.SequenceEqual(Cil.EmitNumeric(plan)), "Unstable CIL image");
        That(wasm.SequenceEqual(NumericWasm.Emit(plan)), "Unstable WebAssembly image");
        var assembly = Assembly.Load(cil);
        That(assembly.GetName().Name == "GiveNumeric" &&
            assembly.GetReferencedAssemblies().All(a => a.Name is "System.Runtime" or "System.Private.CoreLib"),
            "Unexpected CIL assembly or dependency");
        var method = assembly.GetType("Give.Generated.Numeric", throwOnError: true)!.GetMethod("Run")!;
        That(method.IsPublic && method.IsStatic && method.GetParameters() is [_, { IsOut: true }],
            "Expected public static Run(long[], out long)");
        var run = method.CreateDelegate<Run>();
        foreach (var row in cases)
        {
            long value = -123;
            int status = run([.. row.Cells], out value);
            row.Check("CIL", new(status, value));
        }

        var temp = Directory.CreateTempSubdirectory("give-verify-");
        try
        {
            string folder = temp.FullName;
            string input = string.Concat(cases.Select(row => row + "\n"));
            File.WriteAllBytes(Path.Combine(folder, "GiveNumeric.wasm"), wasm);
            var script = Path.Combine(AppContext.BaseDirectory, "run.cjs");
            int arity = plan.InputLayout?.Leaves.Length ?? 1;
            CheckRows("Wasm", Execute(folder, "node", [script, arity.ToString()], input));
            if (native != null) CheckRows("Native AOT", native.Run(cil, arity, input));
        }
        finally { temp.Delete(true); }

        void CheckRows(string target, string output)
        {
            using var reader = new StringReader(output);
            foreach (var row in cases)
            {
                var line = reader.ReadLine();
                if (line?.Split(',') is not [var status, var value])
                    throw new InvalidOperationException($"{target} returned '{line}' for {row}");
                row.Check(target, new(int.Parse(status), long.Parse(value)));
            }
            That(reader.ReadLine() == null, $"{target} emitted extra results");
        }
    }

}

// Restore the isolated host once. Each image gets fresh compiler and linker
// outputs and the exact bytes just executed by the CIL check.
internal sealed class NativeHost : IDisposable
{
    private readonly DirectoryInfo work = Directory.CreateTempSubdirectory("give-native-");
    private int image;
    private bool restored;

    public void Dispose() => work.Delete(true);

    public string Run(byte[] cil, int arity, string input)
    {
        string host = work.CreateSubdirectory("host").FullName;
        string kernel = work.CreateSubdirectory("kernel").FullName;
        File.WriteAllBytes(Path.Combine(kernel, "GiveNumeric.dll"), cil);
        File.WriteAllText(Path.Combine(kernel, "PublishedCells.g.cs"), $$"""
            internal static class PublishedCells
            {
                internal const string Unsigned = "{{new string('0', arity + 1)}}";

                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void CheckHost()
                {
                    if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                        throw new System.Exception("Expected a native executable.");
                }
            }
            """);
        string[] common = ["NumericHost.csproj", "-m:1", "--use-current-runtime",
            "-p:PublishAot=true", "-p:SelfContained=true", "-p:KernelDir=" + kernel];
        if (!restored)
        {
            foreach (string file in new[] { "NumericHost.csproj", "Program.cs" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Host", file), Path.Combine(host, file), true);
            Execute(host, "dotnet", ["restore", .. common, "-p:Configuration=Release"], "", publish: true);
            restored = true;
        }
        string output = work.CreateSubdirectory($"app{++image}").FullName;
        Execute(host, "dotnet", ["publish", .. common, "-c", "Release", "--no-restore",
            $"-p:IntermediateOutputPath=obj/image{image}/", "-o", output], "", publish: true);
        string binary = Path.Combine(output, OperatingSystem.IsWindows() ? "GiveApp.exe" : "GiveApp");
        return Execute(output, binary, [], input);
    }
}

internal static class TestProcess
{
    public static string Execute(string folder, string file, string[] args, string input, bool publish = false)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        if (publish) start.Environment["DOTNET_PROCESSOR_COUNT"] = "2";
        using var process = Process.Start(start) ?? throw new Exception($"Could not start {file}");
        using var stop = new CancellationTokenSource(publish ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(1));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.WriteAsync(input.AsMemory(), stop.Token).GetAwaiter().GetResult();
            process.StandardInput.Close();
            process.WaitForExitAsync(stop.Token).GetAwaiter().GetResult();
            var output = stdout.WaitAsync(stop.Token).GetAwaiter().GetResult();
            var error = stderr.WaitAsync(stop.Token).GetAwaiter().GetResult();
            That(process.ExitCode == 0, $"{file} exited {process.ExitCode}\n{error}\n{output}");
            return output;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out running {file}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }
}
