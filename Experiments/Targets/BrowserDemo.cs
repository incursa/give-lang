// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;

namespace Monad.Targets;

internal static class BrowserDemo
{
    public static void Write(string destination)
    {
        string original = File.ReadAllText("examples/typed/contacts.msf");
        string[] names = ["Send", "SendVerified", "SendCustomer"];
        var cases = new List<object>();
        for (int mask = 0; mask < 8; mask++)
        {
            string text = original;
            for (int i = 0; i < names.Length; i++)
            {
                var arg = (mask & 1 << i) == 0 ? "customer" : "employee";
                text = text.Replace(i == 0 ? "Send(employee)" : $"{names[i]}(customer)", $"{names[i]}({arg})");
            }
            var tree = SyntaxTree.ParseText(text);
            var result = new Compilation(tree).Emit();
            if (result.Success != (mask < 2) || result.Diagnostics.Any(d => d.Code != "MS3058") ||
                result.Diagnostics.Length != (mask >> 1 & 1) + (mask >> 2 & 1))
                throw new InvalidDataException($"Unexpected binding for contact choices {mask}.");
            var kernel = result.Success ? Kernel.Compile(text, "raw") : null;
            var wasm = kernel == null ? null : WasmEmitter.Emit(kernel.Graph, kernel.Index);
            cases.Add(new
            {
                text, wasm,
                llvm = kernel == null ? null : LlvmEmitter.Emit(kernel.Graph, kernel.Index),
                expected = kernel?.Expected(7),
                errors = result.Diagnostics.Select(d => $"{d.Code} · {d.Message}")
            });
        }

        string page = File.ReadAllText("Experiments/Targets/browser.html");
        File.WriteAllText(destination, page.Replace("/*PROGRAMS*/", JsonSerializer.Serialize(cases)));
        Console.WriteLine($"Wrote {destination} with eight prechecked variants.");
    }
}
