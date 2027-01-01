// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Json;
using Monad.Computation;

namespace Monad.Library.Duplex;

// Emit one typed computation per live occurrence. Roslyn supplies the IL
// state machines. The delivered assembly contains no plan or evaluator.
internal static class ManagedEmitter
{
    internal static string Generate(Lowered program)
    {
        var code = new StringBuilder("""
            using System.Globalization;
            namespace Give.Generated;
            public static partial class Application
            {
            """);
        string grant = program.Decoder == null ? "null" : JsonSerializer.Serialize(program.Endpoint);
        code.AppendLine().AppendLine($"    private static readonly string RequiredGet = {grant};");
        code.AppendLine("    public static async Task<int> Invoke(Func<Task<string>> read, Func<string, Task> write, Func<Task<byte[]>> send) {");
        foreach (var op in program.Slots.Select(a => a.Name).Distinct())
        {
            string? binding = op switch { Lowering.Read => "read", Lowering.Write => "write", Lowering.Send => "send", _ => null };
            if (binding != null) code.AppendLine($"        ArgumentNullException.ThrowIfNull({binding});");
        }
        foreach (var a in program.Slots)
        {
            string type = a.Type switch
            {
                "bytes" => "byte[]", "text" => "string", "int" => "int",
                _ => throw new InvalidDataException($"Unsupported managed type {a.Type}.")
            };
            string Arg(int i) => $"(await v{a.Inputs[i]})";
            string expression = a.Name switch
            {
                Lowering.Read => "await read()",
                Lowering.Send => "await send()",
                Lowering.Write => "0",
                "Text" => JsonSerializer.Serialize(a.Text),
                "Const" => a.Literal!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "Copy" => Arg(0),
                "ParseInt" => $"DecimalInt({Arg(0)})",
                "Decode" => $"Decode({Arg(0)})",
                "FormatInt" => $"{Arg(0)}.ToString(CultureInfo.InvariantCulture)",
                "Add" => $"checked({Arg(0)} + {Arg(1)})",
                "Sub" => $"checked({Arg(0)} - {Arg(1)})",
                "Mul" => $"checked({Arg(0)} * {Arg(1)})",
                _ => throw new InvalidDataException($"Unsupported managed operation {a.Name}.")
            };
            if (a.After.IsEmpty && a.Name is "Text" or "Const")
            {
                code.AppendLine($"        var v{a.Id} = Task.FromResult({expression});");
                continue;
            }
            code.AppendLine($"        async Task<{type}> F{a.Id}() {{");
            foreach (int id in a.After.Distinct()) code.AppendLine($"            await v{id};");
            if (a.Name == Lowering.Write) code.AppendLine($"            await write({Arg(0)});");
            code.AppendLine($"            return {expression};");
            code.AppendLine($"        }} var v{a.Id} = F{a.Id}();");
        }
        // Observe every started operation including those skipped by a
        // failed consumer. Select the escaping fault in model root order.
        code.AppendLine($"        var all = Task.WhenAll(new Task[] {{ {string.Join(", ", program.Slots.Select(a => $"v{a.Id}"))} }});");
        code.AppendLine("        try { await all; } catch {");
        foreach (int id in program.Roots) code.AppendLine($"            await v{id};");
        code.AppendLine("            throw;");
        code.AppendLine("        }");
        code.AppendLine($"        return await v{program.Result};");
        code.AppendLine("    }");
        if (program.Decoder != null) ManagedDecoder.Append(code, program.Decoder);
        return code.AppendLine("}").ToString();
    }
}
