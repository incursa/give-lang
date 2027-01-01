// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
using RetainedEffects;

internal sealed record Ceiling(Domain Definitions, Reference Expected);
internal sealed record Provider(HostBinding Grant, EntryPackage Code);
internal sealed record Deployment(HostPolicy Host, string Target, HostBinding CallbackGrant, ImmutableArray<Provider> Providers);

// One closed specialization. The callback is an explicitly supplied Give
// implementation of a read port. All its downstream operations must be reads.
internal sealed class Review
{
    internal const string Root = "Pay.Checkout", Callback = "Fees.Compute", Leaf = "Mock.Handle";
    private readonly EntryPackage app, callback;
    private readonly object contract, bounds;
    private readonly SortedDictionary<string,string> claims = new(StringComparer.Ordinal);

    internal string[] NewOrChangedSince(Review prior) =>
        [.. claims.Where(p=>prior.claims.GetValueOrDefault(p.Key)!=p.Value).Select(p=>p.Key)];
    private readonly ImmutableHashSet<string> callbackNames;
    internal byte[] Contract => JsonSerializer.SerializeToUtf8Bytes(contract);
    internal static string Pin(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static EntryPackage Verify(EntryPackage source, string route)
    {
        var result = EntryPackage.Read(source.Write());
        var entry = result.Analyze(route);
        Require(result.Exports.Length == 1 && entry.Inputs is ["int"] && entry.Output == "int" &&
            result.Library == null && entry.Requirements.Length <= 64, "Unsupported payment signature.");
        return result;
    }

    private static object Describe(HostRequirement op) => new
    {
        op.Name, op.Inputs, op.Output, effect = op.Effect.ToString(), op.Resource,
        groups = op.Groups.IsDefault ? null : op.Groups.Order(StringComparer.Ordinal).ToArray()
    };

    private static object Surface(Advisory report) => new
    {
        report.Entry, inputs = new[]{"int"}, output = "int",
        operations = report.Hosts.OrderBy(h => h.Contract.Name,StringComparer.Ordinal)
            .Select(h => new { operation = Describe(h.Contract), h.Possible }).ToArray()
    };

    // A concrete export needs no host, abstract interface or declarations.
    internal static byte[] Infer(EntryPackage source, string route, Ceiling? written = null, bool pure = false)
    {
        var package = Verify(source,route);
        var facts = Advisory.Read(package,route);
        if (written != null) written.Definitions.Check(written.Expected,package,route);
        Require(!pure || facts.Hosts.IsEmpty,"External operation violates pure promise.");
        return JsonSerializer.SerializeToUtf8Bytes(new { version = 1, body = Surface(facts) });
    }

    internal Review(EntryPackage source, EntryPackage selected, Ceiling? service,
        Ceiling? substitution, Ceiling? written = null)
    {
        if (service == null || substitution == null)
            throw new InvalidDataException("An abstract interface or callback needs an explicit bound.");
        app = Verify(source, Root);
        callback = Verify(selected, Callback);
        var root = Advisory.Read(app, Root);
        var child = Advisory.Read(callback, Callback);
        Require(root.Hosts.Any(h => h.Contract is { Name:"host.Pay.Quote", Effect:Effect.Read }) &&
            child.Hosts.All(h => h.Contract.Effect == Effect.Read), "Unsupported callback effect.");
        substitution.Definitions.Check(substitution.Expected, callback, Callback);
        foreach (var ceiling in new[]{service,written})
        {
            if (ceiling == null) continue;
            ceiling.Definitions.Check(ceiling.Expected, app, Root);
            ceiling.Definitions.Check(ceiling.Expected, callback, Callback);
        }
        callbackNames = child.Hosts.Select(h=>h.Contract.Name).ToImmutableHashSet(StringComparer.Ordinal);
        foreach (var h in root.Hosts.Concat(child.Hosts))
            Require(claims.TryAdd(h.Contract.Name,JsonSerializer.Serialize(new
                { operation = Describe(h.Contract), h.Possible })), "Ambiguous implementation.");
        contract = new { version = 1, body = Surface(root), port = "host.Pay.Quote", implementation = Surface(child) };
        bounds = new { service = service.Expected, callback = substitution.Expected, written = written?.Expected };
    }

    // Requests are supplied independently. This method returns review data, never a runner.
    internal byte[] Manifest(Deployment request) => Prepare(request).Document;

    private (byte[] Document, Dictionary<string,EntryPackage> Code) Prepare(Deployment request)
    {
        Require(!request.Providers.IsDefault && request.Providers.Length == claims.Count-1 &&
            request.CallbackGrant.Contract.Name == "host.Pay.Quote","Expected explicit grants.");
        var code = new Dictionary<string,EntryPackage>(StringComparer.Ordinal) { ["host.Pay.Quote"] = callback };
        foreach (var provider in request.Providers)
        {
            string name = provider.Grant.Contract.Name;
            var leaf = Verify(provider.Code, Leaf);
            Require(leaf.Analyze(Leaf).Requirements.IsEmpty, "Unreviewed provider dependency.");
            Require(code.TryAdd(name,leaf),"Duplicate provider.");
        }
        Require(claims.Keys.All(code.ContainsKey), "Missing provider.");
        var grants = request.Providers.Select(p=>p.Grant).Append(request.CallbackGrant)
            .OrderBy(g=>g.Contract.Name,StringComparer.Ordinal).ToArray();
        request.Host.Authorize(request.Target,grants);
        var routes = grants.Select(g=>new
        {
            operation = Describe(g.Contract), g.Scope,
            route = g == request.CallbackGrant ? Callback : Leaf,
            implementation = Pin(code[g.Contract.Name].Write())
        });
        var document = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, contract, bounds, application = Pin(app.Write()), request.Target, routes
        });
        return (document,code);
    }

    // The trusted pin is external review state. Byte equality with a fresh
    // derivation also rejects unknown fields, stale claims and duplicate keys.
    internal Func<int,bool,int> Relink(Deployment request, ReadOnlySpan<byte> proposal,
        string trustedPin, Action<string> trace)
    {
        Require(proposal.Length <= 1<<20 && Pin(proposal)==trustedPin,"Unapproved relink.");
        var (document,code) = Prepare(request);
        Require(proposal.SequenceEqual(document),"Stale or noncanonical manifest.");
        var grants = request.Providers.Select(p=>p.Grant).Append(request.CallbackGrant).ToArray();
        var root = app.Link([Root],[..grants.Where(g=>!callbackNames.Contains(g.Contract.Name))])[Root];
        var child = callback.Link([Callback],[..grants.Where(g=>callbackNames.Contains(g.Contract.Name))])[Callback];
        var leaves = request.Providers.ToDictionary(p=>p.Grant.Contract.Name,
            p=>code[p.Grant.Contract.Name].Link([Leaf],[])[Leaf], StringComparer.Ordinal);
        return (arg, guided) =>
        {
            object Run(LinkedEntry entry, object[] args)
            {
                var runner = new EntryRunner(entry,(binding,values)=>{
                    var name = binding.Contract.Name;
                    trace($"{name}({values[0]})");
                    return Run(name=="host.Pay.Quote" ? child : leaves[name],values);
                });
                return guided ? runner.Run(args) : runner.RunChecked(args);
            }
            return (int)Run(root,[arg]);
        };
    }
}
