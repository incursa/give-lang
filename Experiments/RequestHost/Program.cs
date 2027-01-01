// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;

// A single-owner, line-framed application host. The policy field is a test
// fixture supplied by the caller. This is not an HTTP authentication system.
bool billing = args is ["--billing" or "--billing-checked", _];
bool serve = args is ["--serve", _, ..];
if (!serve && !billing && args.Length != 1) { Console.Error.WriteLine("Expected a checked package path."); return 2; }
try
{
    using var input = File.OpenRead(serve ? args[1] : args[^1]);
    if (serve && args is ["--serve", _, "--catalog", ..])
        return EntryService.Run(null, args[3..], EntryCatalog.Read(input));
    if (serve && args[2..] is ["--scalar", ..])
    {
        if (args.Length < 4 || !EntryRegistry.Qualified(args[3]))
            throw new InvalidDataException("Expected --scalar Qualified.Name before other service options.");
        if (input.Length > ScalarPlan.MaxBytes) throw new InvalidDataException("Oversized scalar plan.");
        var body = new byte[input.Length];
        input.ReadExactly(body);
        return EntryService.Run(null, args[4..], scalar: ScalarPlan.Read(body), route: args[3]);
    }
    if (input.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Oversized entry package.");
    var bytes = new byte[input.Length];
    input.ReadExactly(bytes);
    var package = EntryPackage.Read(bytes);
    if (serve) return EntryService.Run(package, args[2..]);
    if (billing) return Billing.Run(package, args[0] == "--billing-checked");
    var service = new Service(package);
    while (Console.ReadLine() is { } line) Console.WriteLine(service.Handle(line));
    return 0;
}
catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

sealed class Service
{
    private readonly Dictionary<string, EntryRunner> routes;
    private readonly List<string> observed = [];
    private int sequence, publications;
    private string[] request = [];
    private bool allowed;
    private CancellationTokenSource? current;

    public Service(EntryPackage package)
    {
        HostBinding Hook(string name, string? resource = null) =>
            new(new("host.Store.Api." + name, ["int"], "int",
                resource == null ? Effect.Read : Effect.Ordered, resource), resource);
        var linked = package.Link(["Store.Api.Total", "Store.Api.Sale", "Store.Api.Status"],
            [Hook("Authorize", "policy"), Hook("Header"), Hook("Body"), Hook("Publish", "history")]);
        routes = new(StringComparer.Ordinal);
        foreach (var (name, value) in linked)
        {
            if (value.Entry.Inputs is not ["int"] || value.Entry.Output != "int")
                throw new InvalidDataException($"Unexpected route signature for {name}.");
            routes.Add(name, new(value, Invoke));
        }
    }

    private object Invoke(HostBinding binding, object[] arguments)
    {
        string name = binding.Contract.Name;
        observed.Add(name);
        if (name == "host.Store.Api.Authorize" && (int)arguments[0] == sequence)
        {
            if (request[1] == "cancel")
            {
                current!.Cancel();
                return 0;
            }
            if (request[1] != "allow") throw new UnauthorizedAccessException();
            allowed = true;
            return 1;
        }
        if (!allowed) throw new InvalidDataException("Request has not passed policy.");
        if (name == "host.Store.Api.Publish")
        {
            publications++;
            return arguments[0];
        }
        if ((int)arguments[0] != sequence) throw new InvalidDataException("Mismatched request.");
        int field = name switch
        {
            "host.Store.Api.Body" => 2,
            "host.Store.Api.Header" => 3,
            _ => throw new InvalidDataException("Unbound hook.")
        };
        return int.Parse(request[field], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public string Handle(string line)
    {
        observed.Clear();
        request = line.Split('|', 5);
        allowed = false;
        sequence = checked(sequence + 1);
        object? result = null;
        string? error = null;
        try
        {
            if (request.Length != 4 || !routes.TryGetValue(request[0], out var runner))
                throw new InvalidDataException("Expected route|policy|body|header.");
            using var cancellation = new CancellationTokenSource();
            current = cancellation;
            result = runner.Run([sequence], cancellation.Token);
            if (!allowed) throw new InvalidDataException("Missing policy check.");
        }
        catch (Exception e) when (e is FormatException or ArithmeticException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            error = e.GetType().Name;
            result = null;
        }
        finally { current = null; request = []; }
        return JsonSerializer.Serialize(new { sequence, result, error, observed, publications });
    }
}
