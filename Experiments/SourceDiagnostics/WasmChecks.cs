// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

#if BROWSER_WASM
using System.Text.Json;
using Monad.Compiler;
using Monad.Library;

internal static class WasmChecks
{
    internal static void Emit(string root)
    {
        var source = PositionChecks.Build();
        var compiler = BrowserChecks.Build(root);
        string Output(string file) => Path.Combine(AppContext.BaseDirectory, file);
        File.WriteAllBytes(Output("line.wasm"), BrowserWasm.Emit(source, PositionChecks.Line));
        File.WriteAllBytes(Output("column.wasm"), BrowserWasm.Emit(source, PositionChecks.Column));
        File.WriteAllBytes(Output("line-text.wasm"), BrowserWasm.Emit(source, PositionChecks.LineText));
        File.WriteAllBytes(Output("compiler.wasm"), BrowserWasm.Emit(compiler, "Browser.main"));
        File.WriteAllBytes(Output("offset.wasm"), BrowserWasm.Emit(compiler, BrowserChecks.OrderedOffset));

#if STANDALONE_WASM
        const bool standalone = true;
        File.WriteAllBytes(Output("give-compiler.wasm"),
            BrowserWasm.EmitStandalone(compiler, "Browser.main", BrowserChecks.OrderedOffset));
#else
        const bool standalone = false;
#endif

        static object Point(SourceText file, int offset)
        {
            var (line, column) = file.GetLinePosition(offset);
            return new { text = file.Text, offset, line, column, lineText = PositionChecks.ExpectedText(file, line) };
        }
        static object Input(Example example) => new
        {
            name = example.Name, text = example.Source.Text, offset = example.Start, result = example.Result,
            ordering = Example.Ordering.Contains(example)
        };
        var fixtures = new
        {
            standalone,
            points = PositionChecks.Points().Select(p => Point(p.File, p.Offset)),
            examples = Example.All.Select(Input)
        };
        File.WriteAllBytes(Output("diagnostics.json"), JsonSerializer.SerializeToUtf8Bytes(fixtures));
        Console.WriteLine($"Emitted browser compiler, diagnostic locations and source checks in {AppContext.BaseDirectory}.");
    }
}
#endif
