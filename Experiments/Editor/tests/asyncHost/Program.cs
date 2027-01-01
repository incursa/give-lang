// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

// One local request per process. Only the test driver can release a provider.
// The debugger sees AsyncEntryLog.Read(), never the test controls or receipt.
const string submit = "Fulfillment.Api.Submit", prefix = "host.Fulfillment.Api.";
const string stock = prefix + "Available", price = prefix + "UnitPrice", publish = prefix + "Publish";
string[] files = ["TypesBcl/Binary/Endian.gv", "Fulfillment/Orders.gv", "Fulfillment/Api.gv"];
var source = new GivePackage([.. files.Select(f =>
    new SourceText(File.ReadAllText(Path.Combine("Experiments", f)), Path.GetFileName(f)))],
    entries: [submit, "Fulfillment.Api.Quote"]);
var package = EntryPackage.Read(source.Model.Write());
try
{
    package.Link([submit], []);
    throw new Exception("Unbound service accepted.");
}
catch (InvalidDataException e) when (e.Message.Contains("Missing or incompatible")) { }

var entry = package.Link([submit], [
    new(new(stock, ["int"], "int", Effect.Read)),
    new(new(price, ["int"], "int", Effect.Read)),
    new(new(publish, ["long", "int", "int", "int"], "long", Effect.Ordered, "fulfillment"), "receiver")
])[submit];

using var cancel = new CancellationTokenSource();
var available = new TaskCompletionSource<object>();
var quote = new TaskCompletionSource<object>();
var tokens = new Dictionary<string, CancellationToken>();
int calls = 0, writes = 0;
var runner = new AsyncEntryRunner(entry, (binding, _, token) =>
{
    var name = binding.Contract.Name;
    calls++;
    if (name == publish) writes++;
    tokens.Add(name, token); // Any second invocation fails the fixture.
    return name switch
    {
        stock => available.Task,
        price => quote.Task,
        publish => Task.FromResult<object>(123L),
        _ => throw new Exception("Unknown provider.")
    };
}, maxPending: 2);
var log = new AsyncEntryLog(args[1] == "cap" ? 3 : 4096);
object[] input = [Convert.FromHexString("000000000000002A02010003")];
var request = args[0] == "checked"
    ? runner.RunCheckedAsync(input, cancel.Token, log: log)
    : runner.RunAsync(input, cancel.Token, log: log);

void Inspect(bool finished = false)
{
    while (true)
    {
        var snapshot = log.Read();
        if (finished != request.IsCompleted || finished != snapshot.Finished)
            throw new Exception("Unexpected request completion.");
        Console.WriteLine(JsonSerializer.Serialize(new { snapshot, calls, writes }, JsonSerializerOptions.Web));
        switch (Console.ReadLine())
        {
            case "inspect": continue;
            case "advance": return;
            default: throw new InvalidDataException("Expected test driver.");
        }
    }
}

Inspect();
if (args[1] is "cancel" or "late-fault")
{
    cancel.Cancel();
    if (!tokens[stock].IsCancellationRequested || !tokens[price].IsCancellationRequested)
        throw new Exception("Read cancellation not signaled.");
    Inspect();
    available.SetCanceled(tokens[stock]);
    Inspect(); // UnitPrice deliberately ignores cancellation until released.
    if (args[1] == "late-fault") quote.SetException(new InvalidDataException("private provider fault"));
    else quote.SetResult(11);
    try
    {
        await request;
        throw new Exception("Expected cancellation.");
    }
    catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token) { }
}
else
{
    quote.SetResult(11);
    available.SetResult(10);
    if ((long)await request != 123L) throw new Exception("Missing receipt.");
}
Inspect(finished: true);
