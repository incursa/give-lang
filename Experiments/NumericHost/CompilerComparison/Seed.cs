// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.Library;
using Monad.MapExecution;
using Monad.Runtime;

namespace CompilerComparison;

// The reference frontend bootstraps the compiler application. Only this
// build and test driver has access to the checked implementation.
internal static class Seed
{
    private static EntryRunner Checked(EntryPackage model, string name) =>
        new(model.Link([name], [])[name], (_, _) => throw new InvalidDataException("Unexpected host call."));

    private static void Build(string root, string work)
    {
        string home = Path.Combine(root, "Experiments/SelfHosting");
        string compiler = Path.Combine(home, "WasmCompiler");
        SourceText Read(string file) => new(File.ReadAllText(file, new UTF8Encoding(false, true)), file);
        var digit = Read(Path.Combine(compiler, "Digit.gv"));
        var entries = new GivePackage([
            Read(Path.Combine(root, "examples/collections/Stack.gv")),
            Read(Path.Combine(root, "Experiments/TypesBcl/ScalarText/Positions.gv")),
            Read(Path.Combine(home, "Lexer.gv")), Read(Path.Combine(home, "Assemble.gv")),
            Read(Path.Combine(home, "Parser.gv")), digit, Read(Path.Combine(compiler, "Wasm.gv")),
            Read(Path.Combine(compiler, "Compiler.gv")), Read(Path.Combine(compiler, "Browser.gv"))
        ], entries: ["Browser.main", "Playground.ErrorOffset"]).Model;

        void Save(string name, byte[] bytes)
        {
            using var file = new FileStream(Path.Combine(work, name), FileMode.CreateNew, FileAccess.Write);
            file.Write(bytes);
        }

        Save("browser.json", entries.Write());

        // Use production CIL and ConsoleWasm on the identical, reopened
        // signed-digit kernel. The C# ABI exposes all 256 possible values.
        var probe = new GivePackage([digit, Read(Path.Combine(compiler, "DigitProbe.gv"))],
            entries: ["DigitProbe.main"]).Model;
        Save("digit.json", probe.Write());
        var model = EntryPackage.Read(File.ReadAllBytes(Path.Combine(work, "digit.json")));
        var cil = Cil.EmitConsole(model);
        Save("digit.dll", cil);
        Save("digit.wasm", ConsoleWasm.Emit(model));
        var program = Assembly.Load(cil).GetType("Give.Generated.Program", throwOnError: true)!;
        var oracle = Checked(model, "DigitProbe.main");
        List<int> inputs = [int.MinValue, -8193, -8192, -65, -64, -1, 0, 1, 63, 64, 127, 128, 8191, 8192, int.MaxValue];
        inputs.AddRange(Enumerable.Range(-256, 513));
        var digits = new List<int[]>();
        foreach (int n in inputs.Distinct())
        {
            var app = (ConsoleProgram)Activator.CreateInstance(program)!;
            using var output = new MemoryStream();
            int status = app.Run(null, output, n, out int result);
            int expected = (n & 127) | (n is < -64 or > 63 ? 128 : 0);
            if (status != 0 || result != expected || output.Length != 0 ||
                (int)oracle.RunChecked([n]) != expected)
                throw new InvalidDataException($"Digit mismatch at {n}.");
            digits.Add([n, result]);
        }
        Save("digits.json", JsonSerializer.SerializeToUtf8Bytes(digits));

        // The browser adapter imports these five ready integer operations
        // by their PlanWasm export names. Use the checkout's original emitter.
        var kernels = new List<(string, Activity)>();
        foreach (string name in new[] { "Add", "Sub", "Mul", "Mod", "Less" })
        {
            var plan = Plan.Create([
                new(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
                new(2, Form.Argument, "Parameter", "int", [], [], [], Literal: 1),
                new(3, Form.Apply, name, "int", [1, 2], [], [])
            ], 3);
            kernels.Add((name + ".3", plan.Steps[2].Activity));
        }
        Save("integers.wasm", Monad.PlanWasm.Wasm.Emit(kernels));

        var mismatched = new GivePackage([
            new SourceText("namespace Browser; public int main(string s){return Length(s);}", "Wrong.gv"),
            new SourceText("namespace Playground; public int ErrorOffset(string s){return -1;}", "Location.gv")
        ], entries: ["Browser.main", "Playground.ErrorOffset"]).Model;
        Save("signature.json", mismatched.Write());

        // A valid package with the right signatures and a deliberately
        // unsupported instruction must fail before writing any CIL.
        var other = new GivePackage([
            new SourceText("namespace Browser; public bytes main(string s){return Utf8(s);}", "Other.gv"),
            new SourceText("namespace Playground; public int ErrorOffset(string s){return 10 / Length(s);}", "Offset.gv")
        ], entries: ["Browser.main", "Playground.ErrorOffset"]).Model;
        Save("unsupported.json", other.Write());

        // Both the argument and the record field would overflow if forced.
        var dormant = new GivePackage([
            new SourceText("""
                namespace Browser;
                record Pair { int left; int right; }
                int First(int a, int b) { return a; }
                public bytes main(string s) {
                    int n = Length(s);
                    var pair = Pair(First(n, 2147483647 + n), 2147483647 + n);
                    return Utf8(FormatInt(pair.left));
                }
                """, "Dormant.gv"),
            new SourceText("namespace Playground; public int ErrorOffset(string s){return -1;}", "Location.gv")
        ], entries: ["Browser.main", "Playground.ErrorOffset"]).Model;
        var operations = dormant.Definitions.SelectMany(d => d.Plan.Steps).Select(s => s.Activity.Name).ToArray();
        if (!operations.Contains("Record") || !operations.Any(op => op.StartsWith("call.", StringComparison.Ordinal)) ||
            operations.Count(op => op == "Add") < 1 ||
            !((byte[])Checked(dormant, "Browser.main").RunChecked(["abc"])).AsSpan().SequenceEqual("3"u8))
            throw new InvalidDataException("Expected a dormant overflow in the control package.");
        Save("dormant.json", dormant.Write());
    }

    private delegate int NumericKernel(long[] input, out long value);

    // Independently compile ordinary editor examples with the production
    // numeric CIL backend. The emitted browser programs must agree on faults
    // and values, including intermediate overflow and operand order.
    private static void Numeric()
    {
        foreach (string request in Requests())
        {
            using var doc = JsonDocument.Parse(request);
            var item = doc.RootElement;
            var text = new SourceText(item.GetProperty("source").GetString()!, "Example.gv");
            var result = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(text));
            if (result.Scalar is not { Input: "int", Output: "int" } scalar)
                throw new InvalidDataException($"Expected int main(int) for {text}: {string.Join(", ", result.Diagnostics)}");
            var plan = ScalarPlan.Read(Encoding.UTF8.GetBytes(scalar.Write()));
            var image = Assembly.Load(Cil.EmitNumeric(plan));
            var call = image.GetType("Give.Generated.Numeric", true)!.GetMethod("Run")!.CreateDelegate<NumericKernel>();
            var results = new List<long[]>();
            foreach (var number in item.GetProperty("inputs").EnumerateArray())
            {
                int status = call([number.GetInt32()], out long value);
                results.Add([status, value]);
            }
            Console.WriteLine(JsonSerializer.Serialize(results));
        }
    }

    // Compile each editor example independently with the reference frontend.
    // A source can be valid Give and still exceed a browser fixture's profile.
    private static void Programs()
    {
        foreach (string line in Requests())
        {
            using var request = JsonDocument.Parse(line);
            var item = request.RootElement;
            string source = item.GetProperty("source").GetString()!;
            string? refusal = item.GetProperty("diagnostic").GetString();
            EntryPackage model;
            try
            {
                model = new GivePackage([new SourceText(source, "Example.gv")], entries: ["Sample.main"]).Model;
            }
            catch (InvalidDataException error) when (refusal != null &&
                error.Message.Contains($"error {refusal}:", StringComparison.Ordinal))
            {
                int offset = item.GetProperty("offset").GetInt32();
                if (offset < 0 || offset > source.Length) throw new InvalidDataException("Invalid refusal offset.");
                var (row, column) = new SourceText(source).GetLinePosition(offset);
                string location = $"Example.gv({row + 1},{column + 1}): error {refusal}:";
                if (!error.Message.Contains(location, StringComparison.Ordinal))
                    throw new InvalidDataException($"Expected {location} for {source}", error);
                Console.WriteLine(JsonSerializer.Serialize(new { diagnostic = refusal }));
                continue;
            }

            if (refusal != null) throw new InvalidDataException($"Expected {refusal} for {source}");
            model = EntryPackage.Read(model.Write());
            var oracle = Checked(model, "Sample.main");
            bool console = item.GetProperty("console").GetBoolean();
            Type? program = console
                ? Assembly.Load(Cil.EmitConsole(model)).GetType("Give.Generated.Program", throwOnError: true)
                : null;
            var results = new List<int[]>();
            foreach (var inputs in item.GetProperty("inputs").EnumerateArray())
            {
                int[] args = inputs.EnumerateArray().Select(v => v.GetInt32()).ToArray();
                int status = 0, value = 0;
                try { value = (int)oracle.RunChecked([..args.Cast<object>()]); }
                catch (OverflowException) { status = 1; }
                catch (DivideByZeroException) { status = 2; }
                catch (ArgumentOutOfRangeException) { status = 3; }
                if (program != null)
                {
                    var instance = (ConsoleProgram)Activator.CreateInstance(program)!;
                    using var output = new MemoryStream();
                    int actual = instance.Run(null, output, args.Single(), out int exit);
                    if (status != actual || value != exit || output.Length != 0)
                        throw new InvalidDataException($"Console CIL disagrees for {source}, input {args[0]}.");
                }
                results.Add([status, value]);
            }
            byte[]? wasm = console ? ConsoleWasm.Emit(model) : null;
            Console.WriteLine(JsonSerializer.Serialize(new { results, wasm }));
        }
    }

    // A Windows console code page must not change source text received on a pipe.
    private static IEnumerable<string> Requests()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true), false);
        while (input.ReadLine() is { } line) yield return line;
    }

    private static void Reference(string path)
    {
        var model = EntryPackage.Read(File.ReadAllBytes(path));
        var emit = Checked(model, "Browser.main");
        var locate = Checked(model, "Playground.ErrorOffset");
        foreach (string request in Requests())
        {
            var source = JsonSerializer.Deserialize<string>(request) ?? throw new FormatException();
            var bytes = (byte[])emit.RunChecked([source]);
            var offset = (int)locate.RunChecked([source]);
            Console.WriteLine(JsonSerializer.Serialize(new { bytes, offset }));
        }
    }

    public static void Main(string[] args)
    {
        if (args is ["build", var root, var work]) Build(root, work);
        else if (args is ["reference", var model]) Reference(model);
        else if (args is ["numeric"]) Numeric();
        else if (args is ["programs"]) Programs();
        else throw new ArgumentException("Expected build ROOT WORK, reference MODEL, programs or numeric.");
    }
}
