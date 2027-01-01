#:property TargetFramework=net10.0
#:property NuGetAudit=false
#:property PublishAot=false
#:property TreatWarningsAsErrors=true
// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0


// Run from the repository root after building Library in Release.
// The JIT test process loads the generated assemblies for ABI inspection.
// Native builds run in their own processes with the production SDK projects.
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args is not ([] or ["--aot"])) throw new ArgumentException("Expected [--aot].");
var experiments = Path.GetFullPath("Experiments");
var driver = Path.Combine(experiments, "Library/bin/Release/net10.0/Monad.Library.dll");
var kit = Path.Combine(experiments, "OfflineKit");
var host = Path.Combine(experiments, "NumericHost");
var work = Directory.CreateTempSubdirectory("give-compiled-");
string PathInWork(string name) => Path.Combine(work.FullName, name);

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

string Run(string command, string[] arguments, string input = "", int code = 0, string error = "", bool portable = false)
{
    var start = new ProcessStartInfo(command)
    {
        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work.FullName,
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    if (portable) start.Environment["DOTNET_EnableHWIntrinsic"] = "0";
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.StandardInput.Write(input);
    process.StandardInput.Close();
    process.WaitForExit();
    var stdout = output.GetAwaiter().GetResult();
    var stderr = errors.GetAwaiter().GetResult();
    Check(process.ExitCode == code && stderr.TrimEnd() == error,
        $"{command} {string.Join(' ', arguments)} returned {process.ExitCode}\n{stdout}\n{stderr}");
    return stdout;
}

static string Digest(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

static void Inventory(string folder, params string[] expected)
{
    var actual = Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal);
    Check(actual.SequenceEqual(expected.Order(StringComparer.Ordinal)), $"Unexpected files in {folder}: {string.Join(", ", actual)}");
}

static Assembly Inspect(string path, string? dependency = null, string? unicodeTable = null)
{
    var assembly = Assembly.Load(File.ReadAllBytes(path));
    var resources = assembly.GetManifestResourceNames();
    if (unicodeTable == null)
        Check(resources.Length == 0, $"Embedded resource in {path}");
    else
    {
        Check(resources is ["Give.Console.unicode17"], $"Unexpected runtime resources in {path}");
        using var table = assembly.GetManifestResourceStream(resources.Single())!;
        Check(Convert.ToHexStringLower(SHA256.HashData(table)) == Digest(unicodeTable),
            "The packaged Console Unicode table differs from the portable host.");
    }
    var required = assembly.GetReferencedAssemblies().Select(r => r.Name!)
        .Where(name => !name.StartsWith("System.", StringComparison.Ordinal) && name != "Microsoft.Win32.Primitives");
    Check(required.SequenceEqual(dependency == null ? [] : [dependency]),
        $"Unexpected dependencies in {path}: {string.Join(", ", required)}");
    return assembly;
}

string Compile(string plan, string program)
{
    var folder = PathInWork(Path.GetFileNameWithoutExtension(plan));
    Run("dotnet", [driver, "compile-plan", "--target", "cil", plan, folder]);
    var file = program == "numeric" ? "GiveNumeric.dll" : "GiveConsole.dll";
    if (program == "numeric") Inventory(folder, file, "api.json");
    else
    {
        Inventory(folder, file, "api.json", "GiveConsole.runtimeconfig.json", "Monad.Runtime.dll");
        Inspect(Path.Combine(folder, "Monad.Runtime.dll"),
            unicodeTable: Path.Combine(experiments, "ConsolePortable", "unicode17.json"));
    }
    var dll = Path.Combine(folder, file);
    var api = JsonElement.Parse(File.ReadAllBytes(Path.Combine(folder, "api.json")));
    Check(api.GetProperty("target").GetString() == "cil" && api.GetProperty("program").GetString() == program &&
        api.GetProperty("file").GetString() == file && api.GetProperty("planSha256").GetString() == Digest(plan) &&
        api.GetProperty("imageSha256").GetString() == Digest(dll) && api.GetProperty("cilSha256").GetString() == Digest(dll),
        "Managed deployment identity changed.");
    return dll;
}

string Native(string plan, string dll)
{
    var folder = PathInWork(Path.GetFileNameWithoutExtension(plan) + " native");
    bool windows = OperatingSystem.IsWindows();
    string[] prefix = windows ? ["-3"] : [];
    Run(windows ? "py" : "python3", [..prefix, "-IB", Path.Combine(kit, "sdk_aot.py"), driver, "compile-plan", plan, folder]);
    string name = windows ? "GiveApp.exe" : "GiveApp";
    Inventory(folder, "api.json", name);
    var api = JsonElement.Parse(File.ReadAllBytes(Path.Combine(folder, "api.json")));
    var executable = Path.Combine(folder, name);
    Check(api.GetProperty("target").GetString() == "aot" && api.GetProperty("file").GetString() == name &&
        api.GetProperty("planSha256").GetString() == Digest(plan) && api.GetProperty("cilSha256").GetString() == Digest(dll) &&
        api.GetProperty("imageSha256").GetString() == Digest(executable), "Native deployment identity changed.");
    // Only the executable crosses this boundary.
    var standalone = PathInWork(Path.GetFileNameWithoutExtension(plan) + " standalone" + (windows ? ".exe" : ""));
    File.Move(executable, standalone);
    return standalone;
}

void Rows(string command, string[] arguments, bool portable = false)
{
    const string input = "4\r\n-1\n2147483647\n5,8\n7\0\nbad\n2147483648\n0\n4";
    var actual = Run(command, arguments, input, portable: portable);
    Check(actual.ReplaceLineEndings("\n") == "0,100\n4,0\n1,0\n5,0\n5,0\n5,0\n5,0\n0,0\n0,100\n", actual);
}

void EdgeRows(string command, string[] arguments, bool portable = false)
{
    // Division by -1 overflows at either signed minimum. Its remainder is
    // zero even for long.MinValue, where the CLR rem instruction can trap.
    // The product overflows before widening, and shifts must not mask counts.
    (int Input, string Expected)[] cases =
    [
        (int.MinValue, "0,1"), (-4, "0,715827882"), (-3, "0,1073741824"),
        (-2, "1,0"), (-1, "0,0"), (0, "2,0"), (1, "1,0"), (2, "1,0"),
        (3, "3,0"), (4, "0,1"), (35, "0,-2147483648"), (36, "3,0"),
        (int.MaxValue, "3,0"), (-1, "0,0"), (4, "0,1")
    ];
    var input = string.Join("\n", cases.Select(c => c.Input.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    var rows = Run(command, arguments, input, portable: portable).ReplaceLineEndings("\n").Split('\n');
    Check(rows.Length == cases.Length + 1 && rows[^1] == "", $"Unexpected arithmetic row count from {command}.");
    for (int i = 0; i < cases.Length; i++)
        Check(rows[i] == cases[i].Expected,
            $"{command} row {i + 1} for {cases[i].Input}: expected {cases[i].Expected}, got {rows[i]}.");
}

void Shop(string command, string[] arguments, bool portable = false)
{
    const string prompt = "How many labels?\n";
    foreach (var (input, error) in new[] { ("13", ""), ("-1", "Contract"), ("322122541", "Overflow"), ("four", "InvalidValue") })
    {
        var output = Run(command, arguments, input + "\n", error == "" ? 0 : 1, error, portable);
        Check(output == prompt + (error == "" ? "Price 160 cents\n" : ""), output);
    }
}

void ManagedHost(string dll, string edges, string toggle)
{
    var project = Directory.CreateDirectory(PathInWork("host")).FullName;
    var kernel = Directory.CreateDirectory(PathInWork("kernel")).FullName;
    var app = PathInWork("consumer");
    foreach (string name in new[] { "NumericHost.csproj", "Program.cs" })
        File.Copy(Path.Combine(host, name), Path.Combine(project, name));
    foreach (string name in new[] { "Checked.cs", "Checked.Extra.cs" })
        File.WriteAllText(Path.Combine(project, name), "#error Unexpected checked source");
    string[] build = ["build", project, "-c", "Release", "-m:1", "-nr:false", "-p:UseAppHost=false",
        "-p:NuGetAudit=false", "-p:DebugType=None", "-p:KernelDir=" + kernel, "-o", app];
    Check(Run("dotnet", build, code: 1).Contains("requires GiveNumeric.dll"), "Missing CIL diagnostic.");
    File.Copy(dll, Path.Combine(kernel, "GiveNumeric.dll"));
    Check(Run("dotnet", [..build, "--no-restore"], code: 1).Contains("requires PublishedCells.g.cs"), "Missing framing diagnostic.");

    var client = Path.Combine(app, "GiveApp.dll");
    void Build(string flags)
    {
        File.WriteAllText(Path.Combine(kernel, "PublishedCells.g.cs"),
            $$"""internal static class PublishedCells { internal const string Unsigned = "{{flags}}"; }""");
        Run("dotnet", [..build, "--no-restore"]);
    }
    foreach (string flags in new[] { "", "0x", new string('0', 66) })
    {
        Build(flags);
        Check(Run("dotnet", [client], code: 1, error: "Expected one signedness flag per numeric input and one for the result.") == "",
            "Invalid cell flags accepted.");
    }
    Build("00");
    Inventory(app, "GiveApp.dll", "GiveApp.runtimeconfig.json", "GiveApp.deps.json", "GiveNumeric.dll");
    var assembly = Inspect(client, "GiveNumeric");
    Check(assembly.GetType("Checked") == null && !File.ReadAllText(Path.Combine(app, "GiveApp.deps.json")).Contains("Monad."),
        "Checked host in compiled deployment.");
    Check(Digest(Path.Combine(app, "GiveNumeric.dll")) == Digest(dll), "C# client bound the wrong kernel.");
    Rows("dotnet", [client]);
    Rows("dotnet", [client], portable: true);
    Check(Run("dotnet", [client, "program.json"], code: 1, error: "Provide comma-separated integer rows on stdin.") == "",
        "Compiled host accepted a plan.");

    // Same int -> int ABI. Reuse the compiled host with a different kernel.
    var bound = Path.Combine(app, "GiveNumeric.dll");
    File.Copy(edges, bound, overwrite: true);
    Check(Digest(bound) == Digest(edges), "Stale arithmetic kernel.");
    EdgeRows("dotnet", [client]);
    EdgeRows("dotnet", [client], portable: true);

    // The three-cell ABI uses unsigned transport for the first cell and result.
    // A malformed row can overwrite a prefix, but the next row starts fresh.
    File.Copy(toggle, Path.Combine(kernel, "GiveNumeric.dll"), overwrite: true);
    Build("1001");
    Check(Digest(Path.Combine(app, "GiveNumeric.dll")) == Digest(toggle), "Stale numeric kernel.");
    const string rows = "0,63,1\n7,x,1\n18446744073709551615,0,1\n5,1,x\n1,64,0\n1,64,1\n9,0\n7,2,0";
    var output = Run("dotnet", [client], rows).ReplaceLineEndings("\n");
    Check(output == "0,9223372036854775808\n5,0\n0,18446744073709551614\n5,0\n0,1\n3,0\n5,0\n0,7\n", output);
}

try
{
    var sources = Directory.CreateDirectory(PathInWork("sources"));
    foreach (var sample in new[] { "Starter/Price.gv", "Split/Kiosk.gv", "Split/Rates.gv", "../NumericHost/examples/Toggle.gv" })
    {
        var file = Path.Combine(sources.FullName, Path.GetFileName(sample));
        File.Copy(Path.Combine(kit, sample), file);
        File.WriteAllText(file + ".json", $$"""{"schema":"give.project.v3","source":"{{Path.GetFileName(file)}}"}""");
    }
    var price = PathInWork("price model.json");
    var shop = PathInWork("shop model.json");
    var toggle = PathInWork("toggle model.json");
    File.WriteAllText(price, Run("dotnet", [driver, "project-plan", "sources/Price.gv"]));
    File.WriteAllText(toggle, Run("dotnet", [driver, "project-plan", "sources/Toggle.gv"]));
    File.WriteAllText(shop, Run("dotnet", [driver, "console-plan", "--source", "sources/Rates.gv", "sources/Kiosk.gv"]));
    var edges = PathInWork("arithmetic model.json");
    var source = Path.Combine(sources.FullName, "Edges.gv");
    File.WriteAllText(source, """
        namespace Edges;
        public int main(int n) {
            if (n < -1) { return -2147483648 / (n + 1); }
            if (n <= 0) { return Narrow(-9223372036854775808L % Widen(n)); }
            if (n == 1) { return Narrow((-9223372036854775808L / -Widen(n)) >> 32); }
            if (n == 2) { return Narrow(Widen(1073741824 * n) / 2L); }
            return 1 << (n - 4);
        }
        """);
    File.WriteAllText(source + ".json", """{"schema":"give.project.v3","source":"Edges.gv"}""");
    File.WriteAllText(edges, Run("dotnet", [driver, "project-plan", "sources/Edges.gv"]));
    sources.Delete(recursive: true);
    var numeric = Compile(price, "numeric");
    var console = Compile(shop, "console");
    Inspect(console, "Monad.Runtime");
    var type = Inspect(numeric).GetType("Give.Generated.Numeric", throwOnError: true)!;
    var method = type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
    Check(method.GetParameters() is [{ Name: "input", IsIn: true }, { Name: "value", IsOut: true }], "Numeric ABI changed.");
    var call = method.CreateDelegate<Kernel>();
    foreach (long[] invalid in new long[][] { null!, [], [0, 1], [long.MinValue], [long.MaxValue] })
        Check(call(invalid, out long result) == 5 && result == 0, "Invalid input retained a value.");
    Check(call([4], out long value) == 0 && value == 100, "Invalid numeric result.");
    var arithmetic = Compile(edges, "numeric");
    ManagedHost(numeric, arithmetic, Compile(toggle, "numeric"));
    Shop("dotnet", [console]);
    Shop("dotnet", [console], portable: true);
    Console.WriteLine("PASS source-free numeric and Console CIL, C# ABI, isolated host, refusals and disabled intrinsics");
    if (args is ["--aot"])
    {
        var nativePrice = Native(price, numeric);
        var nativeShop = Native(shop, console);
        var nativeEdges = Native(edges, arithmetic);
        File.Delete(edges);
        File.Delete(shop);
        File.Delete(price);
        File.Delete(toggle);
        Rows(nativePrice, []);
        EdgeRows(nativeEdges, []);
        Shop(nativeShop, []);
        Console.WriteLine("PASS standalone Native AOT, matching CIL digests, arithmetic faults, row recovery and Console faults");
    }
}
finally
{
    work.Delete(recursive: true);
}

delegate int Kernel(long[] input, out long value);
