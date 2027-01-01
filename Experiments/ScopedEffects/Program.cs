// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using FrozenContracts;
using FrozenEffects;
using Monad.Computation;
using Monad.MapExecution;

int checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    checks++;
}
void Invalid(Action run)
{
    try { run(); }
    catch (InvalidDataException) { checks++; return; }
    throw new Exception("Expected rejection");
}

// Supplied independently of generated Give and the host registry.
string[] names = ["Account", "Address", "Stock", "Tax", "Coupon", "Points", "Credit",
    "Shipping", "Zone", "Offer", "Exchange", "Limit", "Refund", "Bundle", "Schedule"];
HostRequirement Reader(string name) => new("host.Orders." + name, ["int"], "int", Effect.Read);
var journal = new HostRequirement("host.Orders.Record", ["int"], "int", Effect.Ordered,
    "journal", ["sales", "review"]);
ImmutableArray<HostRequirement> claims = [.. names.Select(Reader), journal];
const string domainName = "Orders.Pricing";
var domain = new Domain(domainName, claims);
// A review must update this pin deliberately. Do not derive it from the current catalog.
var reference = new Reference(domainName, "300004D1827BD5112278CAAFEFEF20CBBBD9607613EACF3E64AA55185BB04C7E");
var allowed = domain.Expand(reference);
var admin = Reader("Admin");
ImmutableArray<string> catalog = [.. allowed, admin.Name];

var (build, helpers) = Service.Generate();
var package = EntryPackage.Read(build.Model.Write());
var root = Service.Public(allowed);
var inferred = Signature.Analyze(catalog, [.. helpers, root]);
var paths = Service.Explain(root, helpers);
domain.Check(reference, package, Service.Entry);
inferred[Service.Entry].CheckRequirements(package, Service.Entry);
Check(allowed.Length == 16 && helpers.Length == 15, "Service size");
Check(inferred["layer14"].Uses.SetEquals(names.Select(n => Reader(n).Name)), "Transitive private summary");
Check(paths.Keys.ToHashSet().SetEquals(allowed) &&
    package.Analyze(Service.Entry).Requirements.Select(c => c.Name).ToHashSet().SetEquals(allowed),
    "Drill-down differs from retained obligations");
Check(paths[Reader("Account").Name].Split(" -> ").Length == 17, "Lost call depth");
Console.WriteLine($"{Service.Entry} uses {reference.Name} ({allowed.Length} operations, {reference.Digest})");
if (args is ["--explain"])
{
    foreach (var claim in claims)
        Console.WriteLine($"{paths[claim.Name]} (int) -> int {claim.Effect}" +
            (claim.Resource == null ? "" : $" {claim.Resource}({string.Join(",", claim.Groups)})"));
}
else if (args.Length != 0) throw new ArgumentException("Expected no arguments or --explain.");

// A helper silently expands its needs. Global availability cannot relax the public bound.
var widened = helpers.SetItem(0, helpers[0] with { Body = [.. helpers[0].Body, new Host(admin.Name)] });
Invalid(() => Signature.Analyze(catalog, [.. widened, root]));
Invalid(() => new Domain(domainName, [.. claims, admin]).Check(reference, package, Service.Entry));
Invalid(() => new Domain("Orders.Other", claims).Expand(reference));
Invalid(() => new Domain(domainName, [.. claims, journal]));
var smaller = new Domain(domainName, claims.RemoveAt(0));
Invalid(() => smaller.Check(smaller.Id, package, Service.Entry));
var regrouped = new Domain(domainName, claims.SetItem(15, journal with { Groups = ["sales"] }));
Invalid(() => regrouped.Check(reference, package, Service.Entry));
Invalid(() => regrouped.Check(regrouped.Id, package, Service.Entry));
var downgraded = new Domain(domainName, claims.SetItem(15, Reader("Record")));
Invalid(() => downgraded.Check(reference, package, Service.Entry));
Invalid(() => downgraded.Check(downgraded.Id, package, Service.Entry));
var reordered = new Domain(domainName, [.. claims.SetItem(15,
    journal with { Groups = ["review", "sales"] }).Reverse()]);
Check(reordered.Id == reference, "Declaration order should not change identity");

// Bindings are explicit and independent. Never mint them from the domain.
ImmutableArray<HostBinding> grants = [
    .. names.Select(n => new HostBinding(Reader(n))),
    new(journal, "journal-instance"), new(admin)
];
Invalid(() => package.Link([Service.Entry], []));
Invalid(() => package.Link([Service.Entry], grants.RemoveAt(3)));
Invalid(() => package.Link([Service.Entry], grants.SetItem(15, new(journal))));
var linked = package.Link([Service.Entry], grants)[Service.Entry];
Check(!linked.Bindings.ContainsKey(admin.Name), "Excess authority");
var broader = new Domain(domainName, [.. claims, admin]);
broader.Check(broader.Id, package, Service.Entry);
Check(!package.Link([Service.Entry], grants.RemoveAt(16))[Service.Entry].Bindings.ContainsKey(admin.Name),
    "A broader bound should impose no extra provider or demand");
int current = 0;
var attempts = new List<string>();
var runner = new EntryRunner(linked, (binding, values) =>
{
    attempts.Add(binding.Contract.Name);
    int value = (int)values[0];
    if (binding.Contract.Name != journal.Name) return value + 10;
    Check(value == current + 10 && binding.Scope == "journal-instance", "Journal arguments");
    return value;
});
for (int key = 0; key < names.Length; key++)
{
    current = key;
    foreach (bool fast in new[] { false, true })
    {
        attempts.Clear();
        var result = fast ? runner.Run([key]) : runner.RunChecked([key]);
        Check((int)result == key && attempts.SequenceEqual([Reader(names[key]).Name, journal.Name]),
            $"Unexpected demand for key {key}");
    }
}
Storage.Test(Check, Invalid);
Console.WriteLine($"PASS {checks} scoped effect checks");
