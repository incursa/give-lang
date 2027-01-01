// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace Monad.Apps;

internal static class Program
{
    private const string Usage = """
        Apps build FILE.gv DIRECTORY
        Apps run FILE.gv [options]
        Apps debug FILE.gv [--record] [inputs and fault options]
        Apps exec DIRECTORY [options]
        Apps gallery FILE.html FILE.gv ...
        Apps test
        Options: [name=integer ...] [--json] [--trace] [--max-reads 1..256] [--fail resource] [--ignore-cancel input]
        With no options, prompts for values. With options, uses defaults for omitted inputs.
        """;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if ((args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal) || args[0].Contains('=')) &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "app.json")))
                args = ["exec", AppContext.BaseDirectory, .. args];
            switch (args)
            {
                case ["build", var path, var dir]:
                    Package.Build(path, dir);
                    Console.WriteLine($"Built {dir}. Run dotnet \"{Path.Combine(dir, "Apps.dll")}\" or open index.html.");
                    return 0;
                case ["gallery", var file, _, ..]:
                    var apps = args.Skip(2).Select(path =>
                    {
                        var (app, _, wasm, source) = Package.Compile(path);
                        return (app, wasm, source);
                    }).ToArray();
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
                    Package.Browser(apps, file);
                    Console.WriteLine($"Built {apps.Length} apps in {file}.");
                    return 0;
                case ["debug", var fileName, .. var debugOptions]:
                    var fullPath = Path.GetFullPath(fileName);
                    var compiled = Package.Compile(fullPath);
                    return await Launch(compiled.App, compiled.Cil, debugOptions,
                        new DebugSession(fullPath, compiled.Source, Console.In, Console.Out));
                case ["run", var source, .. var options]:
                    var built = Package.Compile(source);
                    return await Launch(built.App, built.Cil, options);
                case ["exec", var directory, .. var options]:
                    var loaded = Package.Read(directory);
                    return await Launch(loaded.App, loaded.Cil, options);
                case ["test"]:
                    WasmTests.Test();
                    DemandTests.Test();
                    PolicyTests.Test();
                    await LifetimeTests.Test().WaitAsync(TimeSpan.FromSeconds(60));
                    await AppTests.Test().WaitAsync(TimeSpan.FromSeconds(60));
                    return 0;
                default:
                    Console.Error.WriteLine(Usage);
                    return 1;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(args is ["test"] ? e.ToString() : e.Message);
            return 1;
        }
    }

    private static async Task<int> Launch(Package app, byte[] cil, string[] args, DebugSession? debug = null)
    {
        bool json = false, trace = false, record = false;
        int? maxReads = null;
        string? fail = null, ignore = null;
        var manifest = app.Manifest;
        var values = manifest.Inputs.ToDictionary(i => i.Name, i => i.Value, StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--record" when debug != null && !record: record = true; break;
                case "--json" when !json: json = true; break;
                case "--trace" when !trace: trace = true; break;
                case "--max-reads" when i + 1 < args.Length && maxReads == null:
                    if (!int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ||
                        limit is < 1 or > 256)
                        throw new ArgumentException("Expected --max-reads between 1 and 256.");
                    maxReads = limit;
                    break;
                case "--fail" when i + 1 < args.Length && fail == null: fail = args[++i]; break;
                case "--ignore-cancel" when i + 1 < args.Length && ignore == null: ignore = args[++i]; break;
                default:
                    if (args[i].Split('=') is not [var name, var raw] || !values.ContainsKey(name) ||
                        !assigned.Add(name) || !int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v))
                        throw new ArgumentException($"Unexpected or duplicate argument '{args[i]}'.\n{Usage}");
                    values[name] = v;
                    break;
            }
        }
        if (trace && json) throw new ArgumentException("Choose --trace or --json.");
        var settings = new Settings(fail, ignore, maxReads ?? 256);
        var eval = Package.Load(cil);
        if (debug != null)
        {
            if (trace || json) throw new ArgumentException("Debug mode uses its own event stream.");
            return await debug.Run(app, eval, values, settings, record);
        }
        if (!json) Console.WriteLine($"{manifest.Title}\n{manifest.Description}\n");
        if (trace)
        {
            Console.WriteLine($"Delayed read capacity: {maxReads?.ToString() ?? "all"}");
            foreach (var input in manifest.Inputs.Where(i => i.DelayMs > 0))
                Console.WriteLine($"input.{input.Name} · {input.DelayMs} ms · {input.Provider} · " +
                    (input.Cancelable ? "cancel when unused" : "keep until settled"));
        }
        do
        {
            if (args.Length == 0)
            {
                var entered = ConsoleLibrary.Prompt(manifest, Console.In, Console.Out);
                if (entered == null) return 0;
                values = entered;
            }
            void Display(Transition e)
            {
                if (trace)
                {
                    var at = app.Sites?.GetValueOrDefault(e.Id);
                    string site = at == null || e.Kind == "drain" ? "" : $" [line {at.Line}, {at.Function}]";
                    Console.WriteLine($"{e.Ms,8:0.0} ms  {e.Kind,-15} {e.Id}{site} {e.Value} {e.Error}");
                }
                else if (e.Kind == "ok" && e.Resource != null && manifest.Outputs.TryGetValue(e.Resource, out var label))
                    Console.WriteLine($"{label}: {e.Value}");
                else if (e.Kind == "failed") Console.WriteLine($"{e.Id} failed: {e.Error}");
                else if (e.Kind == "cancel-request") Console.WriteLine($"Requested cancellation of {e.Resource}.");
                else if (e.Kind == "canceled") Console.WriteLine($"{e.Resource} stopped.");
                else if (e.Kind == "publish") Console.WriteLine($"Result: {e.Value} ({e.Ms:0} ms)");
            }
            var report = await Runtime.Run(app.Graph, manifest, eval, values, settings, json ? null : Display);
            if (json) Console.WriteLine(Format.Json(report));
            else Console.WriteLine($"Scope {(report.Success ? "complete" : "failed")} after {report.Events[^1].Ms:0} ms.");
            if (args.Length != 0 || Console.IsInputRedirected || manifest.Inputs.Length == 0)
                return json || report.Success ? 0 : 2;
            Console.WriteLine("\nEnter new inputs or Q to quit.");
        } while (true);
    }
}
