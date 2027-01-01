// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

try
{
    switch (args)
    {
        case ["--filter", "reference"]:
            ReferenceChecks.Run();
            break;
        case ["--filter", "browser", string root]:
            BrowserChecks.Run(root, Example.All);
            break;
        case ["--filter", "ordering", string root]:
            BrowserChecks.Run(root, Example.Ordering);
            break;
        case ["--filter", "positions"]:
            PositionChecks.Run();
            break;
        case ["--emit-wasm", string root]:
#if BROWSER_WASM
            WasmChecks.Emit(root);
            break;
#else
            throw new InvalidOperationException("Build with -p:BrowserBackend=<library directory> to emit Wasm.");
#endif
        default:
            Console.Error.WriteLine("Expected --filter reference|positions, --filter browser|ordering <root> or --emit-wasm <root>.");
            return 2;
    }
    return 0;
}
catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

internal static class Check
{
    internal static void That(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
