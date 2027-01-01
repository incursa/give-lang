// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Library;
using Monad.Library.Duplex;
using static Monad.Library.Duplex.DuplexProfile;
using Monad.Computation;
using Monad.MapExecution;
using System.Security.Cryptography;

try
{
    if (args is ["--save-model", "--duplex", var callerPath, var output])
    {
        var saved = SourcePackage(callerPath).Write();
        WriteNew(output, saved);
        Console.WriteLine($"Verified duplex model SHA256 {Hash(saved)}");
        return 0;
    }
    if (args is not ["--target", var target, var input, var source, var destination, .. var options] ||
        target is not ("cil" or "aot" or "wasm") || input is not ("--duplex" or "--model") ||
        options is not ([] or ["--check-reference"] or ["--allow-get", _] or ["--allow-get", _, "--check-reference"]))
        throw new ArgumentException("Expected --target cil|aot|wasm --duplex SOURCE.gv|--model MODEL OUTPUT [--allow-get NAME] [--check-reference]");
    var endpoint = options.Length >= 2 ? options[1] : "price";
    var profile = new DuplexProfile(endpoint);

    var model = input == "--model" ? File.ReadAllBytes(source) : SourcePackage(source).Write();
    if (options is [.., "--check-reference"])
    {
        // The control always uses the single-write program. The supplied
        // source can have a different number of reads and writes.
        using var reader = new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("Calculator.gv")!);
        var control = new SourceText(reader.ReadToEnd(), "Calculator.gv");
        var duplex = EntryPackage.Read(Bind(control, true).Write());
        await CheckReference(Link(duplex, true), true);
        var ordered = EntryPackage.Read(Bind(control, false).Write());
        await CheckReference(Link(ordered, false), false);
        Refuse(() => Link(ordered, true));
        Refuse(() => Link(duplex, false));
        Refuse(() => GivePackage.BindConsole(control, HttpLibrary()));
        Refuse(() => Bind(new SourceText("namespace Other; import Give.Console; read int Extra(); " +
            "public int main() { return Extra(); }", "Other.gv"), true));
        CheckHelperBoundary();
        Console.WriteLine("PASS default isolation, private helper boundary, app hook refusal and incompatible grants");
        await PromptChecks.Run(source => Link(EntryPackage.Read(Bind(new SourceText(source, "Prompt.gv")).Write()), true));
    }
    Console.WriteLine($"Model SHA256 {Hash(model)}");
    if (target == "wasm")
    {
        var image = profile.Lower(EntryPackage.Read(model)).Wasm();
        WriteNew(destination, image);
        Console.WriteLine($"Wasm {image.Length} bytes  SHA256 {Hash(image)}");
    }
    else ModelCompiler.Write(target, model, destination, duplex: profile);
    return 0;
}
catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Pending compilation ({args.ElementAtOrDefault(1)}): {ex.Message}");
    return 1;
}

static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static void WriteNew(string destination, byte[] bytes)
{
    using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
    file.Write(bytes);
}

static EntryPackage SourcePackage(string source) =>
    Bind(ReplayFiles.Saved(source, false, out _, out _));

static void Refuse(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("Expected refusal.");
}

static void CheckHelperBoundary()
{
    const string ask = "string Ask(string q) { serial prompt { Console.WriteLine(q); var line = Console.ReadLine(); } return line; } ";
    const string main = "public int main() { return ParseInt(Ask(\"Count?\")); }";
    SourceText Source(string body) => new("namespace Count; import Give.Console; " + body, "Count.gv");
    var caller = Source(ask + main);
    Bind(caller, true);
    Refuse(() => GivePackage.BindConsole(caller));
    Refuse(() => Bind(caller, false));
    Refuse(() => Bind(Source("public " + ask + main), true));
    Refuse(() => Bind(Source(ask + main.Replace("main()", "main(int quantity)")), true));
    Refuse(() => Bind(Source("import Give.Http; int Fetch() { var r = GetText(\"price\", 16); return ParseInt(r.body); } " +
        "public int main() { return Fetch(); }"), true));
}

static async Task CheckReference(LinkedEntry linked, bool duplex)
{
    var steps = linked.Entry.Plan.Steps;
    var read = steps.Single(s => s.Activity.Name == "host.Calculator.Console.ReadLine");
    var write = steps.Single(s => s.Activity.Name == "host.Calculator.Console.WriteLine");
    if (write.Previous != (duplex ? null : (int?)read.Activity.Id))
        throw new InvalidOperationException("Incorrect console ordering.");
    var input = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
    var price = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
    var line = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int reads = 0, prices = 0, writes = 0;
    Task<object> Request(HostBinding binding, object[] args, CancellationToken token)
    {
        switch (binding.Contract.Name)
        {
            case "host.Calculator.Console.ReadLine": reads++; break;
            case "host.Give.Http.SendV3":
                if (args is not ["GET", "price", "", byte[] { Length: 0 }, byte[] { Length: 0 }, 16])
                    throw new InvalidOperationException("Unexpected HTTP request.");
                prices++;
                break;
            case "host.Calculator.Console.WriteLine":
                writes++;
                line.SetResult((string)args[0]);
                return Task.FromResult<object>(0);
            default: throw new InvalidOperationException();
        }
        if (reads == 1 && prices == 1) started.TrySetResult();
        return binding.Contract.Resource == "http" ? price.Task : input.Task;
    }
    var timeout = TimeSpan.FromSeconds(10);
    var done = new AsyncEntryRunner(linked, Request).RunAsync([]);
    await started.Task.WaitAsync(timeout);
    price.SetResult(new byte[] { 0, 200, 51, 50, 53 });
    if (duplex && (await line.Task.WaitAsync(timeout) != "300" || done.IsCompleted))
        throw new InvalidOperationException("Expected the price before input.");
    input.SetResult("4");
    if (!Equals(await done.WaitAsync(timeout), 1200) || (reads, prices, writes) != (1, 1, 1) ||
        await line.Task.WaitAsync(timeout) != "300")
        throw new InvalidOperationException("Unexpected reference execution.");
    Console.WriteLine(duplex ? "PASS duplex price before input" : "PASS shared receiver keeps its read predecessor");
}
