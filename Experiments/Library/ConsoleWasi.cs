// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Monad.Library;

// Lower verified demand edges to ordinary functions. AssemblyScript provides
// linear-memory strings and collection of dead temporaries across loop visits.
internal sealed class ConsoleWasi(ConsoleTarget.Program program) : ConsoleTarget
{
    private readonly StringBuilder code = new();
    private int id;
    private void Line(string statement) => code.AppendLine(statement);

    internal static void Write(EntryPackage package, string stage)
    {
        var plan = new Program(package, allowText: true);
        var emitter = new ConsoleWasi(plan);
        emitter.Emit(plan);
        emitter.Start(plan);
        string compiler = Environment.GetEnvironmentVariable("GIVE_ASC") ?? "";
        if (!Path.IsPathFullyQualified(compiler) || !File.Exists(compiler))
            throw new InvalidDataException("Set GIVE_ASC to the absolute path of AssemblyScript bin/asc.js.");
        string source = Path.Combine(stage, "console.ts");
        using (var writer = new StreamWriter(source))
        {
            using var runtime = new StreamReader(typeof(ConsoleWasi).Assembly.GetManifestResourceStream("Give.Wasi.ts")!);
            writer.WriteLine(runtime.ReadToEnd());
            if (plan.Cells.Any(c => c.Name is "GraphemeAt" or "GraphemeCount" or "DisplayWidth"))
            {
                using var ranges = new StreamReader(typeof(ConsoleWasi).Assembly.GetManifestResourceStream("Give.Wasi.unicode17")!);
                writer.WriteLine($"const ranges: StaticArray<i32> = {ranges.ReadToEnd()};");
            }
            else writer.WriteLine("const ranges: StaticArray<i32> = [];");
            writer.Write(emitter.code);
        }
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = stage, UseShellExecute = false,
            ArgumentList = { compiler, "console.ts", "--use", "abort=", "--outFile", "GiveConsole.wasm" }
        };
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new InvalidDataException("WASI compilation requires Node on PATH.", error);
        }
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(Path.Combine(stage, "GiveConsole.wasm")))
            throw new InvalidDataException("WASI compilation failed. No image was published.");
        File.Delete(source);
    }

    private void Start(Program plan)
    {
        Line("export function _start(): void {");
        if (plan.Argument)
        {
            Line("const input = argument();");
            if (plan.TextArgument) Line("textArg = input;");
            else Line("if (!failure) intArg = integerArgument(input);");
            Line("if (failure) finish(failure, 0);");
        }
        Line("let status = 0;");
        foreach (int root in plan.Roots) Join(root);
        Line($"finish(status & 255, v{plan.Result});");
        Line("}");
    }

    private string Default(int i) => program.Cells[i - 1].Text ? "\"\"" : "0";
    protected override void Begin(Cell value)
    {
        id = value.Id;
        Line($"let v{id}: {(value.Text ? "string" : "i32")} = {Default(id)};");
        Line($"let saved{id} = -1;");
        Line($"function need{id}(): i32 {{");
        Line($"if (saved{id} == -1) saved{id} = compute{id}();");
        Line($"return saved{id}; }}");
        Line($"function compute{id}(): i32 {{ let status = 0;");
    }

    protected override void Finish() => Line("return status; }");
    protected override void Join(int input) => Line($"status = join(status, need{input}());");
    protected override void Check() => Line("if (status) return status;");
    protected override void Guard(int input) => Line($"if ({(input > 0 ? "!" : "")}v{Math.Abs(input)}) return 0;");
    protected override void Choose(int input) => Line($"if (v{input}) {{");
    protected override void Observe(bool code)
    {
        Line("if (status >> 8) return (status >> 8) * 257;");
        if (code) Line($"v{id} = status; status = 0;");
    }

    protected override void ChooseSuccess() => Line("if (!status) {");
    protected override void Otherwise() => Line("} else {");
    protected override void End() => Line("}");
    protected override void Fail(int code) => Line($"status = {code};");
    protected override void Present() => Line($"v{id} = 1;");
    protected override void Copy(int input) => Line($"v{id} = v{input};");

    protected override void OpenLoop(Loop loop)
    {
        Line($"v{loop.State} = v{loop.Seed};");
        Line($"v{loop.Index} = {(loop.Start == 0 ? "0" : $"v{loop.Start}")};");
        Line($"while (v{loop.Index} < v{loop.End}) {{");
        for (int i = loop.Index + 1; i <= loop.Last; i++)
            Line($"saved{i} = -1; v{i} = {Default(i)};");
    }

    protected override void CloseLoop(Loop loop)
    {
        Line($"v{loop.State} = v{loop.Next};");
        Line($"if (v{loop.Stop}) break;");
        Line($"v{loop.Index}++; }}");
    }

    protected override void Operation(Cell value)
    {
        string[] args = [..value.Inputs.Select(i => $"v{i}")];
        string x = args.ElementAtOrDefault(0) ?? "", y = args.ElementAtOrDefault(1) ?? "";
        string op = value.Name;
        string expression = op switch
        {
            _ when value.Op.Text is string literal => JsonSerializer.Serialize(literal),
            _ when value.Op.Form == Form.Constant => value.Op.Literal!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ when value.Op.Form == Form.Argument => value.Text ? "textArg" : "intArg",
            "SupportsColor" or "SupportsStyle" or "IsInteractive" => "0",
            "Write" or "WriteLine" => $"write(1, {x}, {(op == "Write" ? "false" : "true")})",
            "WriteStyled" or "WriteLineStyled" => $"styled({x}, {y}, {(op == "WriteStyled" ? "false" : "true")})",
            "ReadLine" or "Read" or "HasLine" or "GraphemeCount" or "GraphemeAt" or "DisplayWidth" or
            "CodePoint" or "CodePointAt" or "CodePointRange" or "CodePointCount" or "Concat" =>
                $"{op}({string.Join(", ", args)})",
            "FormatInt" => $"{x}.toString()",
            "ParseInt" => $"parseDecimal({x}, true)",
            "Length" => $"{x}.length",
            "Trim" => $"{x}.trim()",
            "Flag" => x,
            "Truth" or "Nonzero" => $"i32({x} != 0)",
            "Not" => $"i32(!{x})",
            "BitNot" => $"~{x}",
            "Same" => $"i32({x} == {y})",
            "Different" => $"i32({x} != {y})",
            "Less" => $"i32({x} < {y})",
            "Greater" => $"i32({x} > {y})",
            "AtMost" => $"i32({x} <= {y})",
            "AtLeast" => $"i32({x} >= {y})",
            "BitAnd" => $"{x} & {y}",
            "BitOr" => $"{x} | {y}",
            "BitXor" => $"{x} ^ {y}",
            "Add" => $"narrow(i64({x}) + {y})",
            "Sub" => $"narrow(i64({x}) - {y})",
            "Mul" => $"narrow(i64({x}) * {y})",
            "Div" => $"narrow(i64({x}) / {y})",
            "Mod" => $"narrow(i64({x}) % {y})",
            "Shl" => $"{x} << {y}",
            "Shr" => $"{x} >> {y}",
            "Ushr" => $"{x} >>> {y}",
            "RotateLeft" => $"rotl<i32>({x}, {y})",
            "RotateRight" => $"rotr<i32>({x}, {y})",
            _ => throw Unsupported($"WASI operation '{op}' at slot {value.Op.Id}")
        };
        if (op is "Div" or "Mod") Line($"if (!{y}) return 2;");
        if (op is "Shl" or "Shr" or "Ushr" or "RotateLeft" or "RotateRight")
            Line($"if (u32({y}) >= 32) return 3;");
        Line("failure = 0;");
        Line($"v{id} = {expression};");
        Line("status = failure;");
    }
}
