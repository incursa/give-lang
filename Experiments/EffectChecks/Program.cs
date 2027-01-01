// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
    checks++;
}

void Reject(Action action, string expected)
{
    try { action(); }
    catch (InvalidDataException error) when (error.Message.Contains(expected, StringComparison.Ordinal))
    {
        checks++;
        return;
    }
    throw new Exception("Expected rejection containing " + expected);
}

static EntryPackage Compile(string source) =>
    EntryPackage.Read(new GivePackage([new(source, "Shop.gv")]).Model.Write());

static EntryPackage Shop(int add = 1, bool log = false, bool callback = false, string groups = "post,audit") =>
    Compile($$"""
        namespace Shop;
        read int Quote(int n);
        read int Backup(int n);
        ordered bank({{groups}}) int Charge(int n);
        ordered journal int Log(int n);
        private int Adjust(int n) { return n+{{add}}; }
        private int Keep(int n, int spare) { return Adjust(n); }
        public int Pay(int n) requires (n>0) {
            var value=Keep(Quote(n),{{(callback ? "Backup(n)" : "0")}});
            var posted=Charge(value);
            {{(log ? "var logged=Log(posted);" : "")}}
            return value;
        }
        public int Choose(int n) { return if (n>0) { Quote(n) } else { Backup(n) }; }
        public int Batch(int n) {
            var total=0;
            for (var i=0;i<n;i++) { var posted=Log(i); total=total+i; }
            return total;
        }
        public int Clean(int n) { return Adjust(n); }
        """);

const string pay = "Shop.Pay";
var package = Shop();
var baseline = EntryEffects.Infer(package, pay);
var quote = new HostRequirement("host.Shop.Quote", ["int"], "int", Effect.Read);
var charge = new HostRequirement("host.Shop.Charge", ["int"], "int", Effect.Ordered, "bank", ["post", "audit"]);
var backup = quote with { Name = "host.Shop.Backup" };
Check(baseline.Operations is [{ Requirement.Name: "host.Shop.Charge", Possible: true },
{ Requirement.Name: "host.Shop.Quote", Possible: true }], "ordered root or quote missing");
Check(baseline.Operations[0].Requirement.Groups is ["audit", "post"], "group order");
Check(baseline.Operations.All(op => op.Sites is [{ Body: pay, Possible: true }]), "site attribution");
var contract = baseline.Write();
Check(Encoding.UTF8.GetString(contract) ==
    """{"schema":"give.effects.v1","export":"Shop.Pay","inputs":["int"],"output":"int","operations":[{"name":"host.Shop.Charge","inputs":["int"],"output":"int","effect":"ordered","resource":"bank","groups":["audit","post"],"possible":true},{"name":"host.Shop.Quote","inputs":["int"],"output":"int","effect":"read","resource":null,"groups":null,"possible":true}]}""",
    "canonical bytes changed");
Check(baseline.ContractSha256 == Convert.ToHexString(SHA256.HashData(contract)) &&
    baseline.PackageSha256 == Convert.ToHexString(SHA256.HashData(package.Write())), "identity mismatch");
contract[0] = 0;
Check(baseline.Write()[0] == '{', "mutable contract bytes");
var ordered = new EntryPackage([.. package.Definitions.Reverse()], [.. package.Exports.Reverse()], package);
var roundTrip = EntryEffects.Infer(EntryPackage.Read(ordered.Write()), pay, [quote, charge, backup]);
Check(roundTrip.Write().SequenceEqual(baseline.Write()) && baseline.PackageSha256 == roundTrip.PackageSha256,
    "repeat pin, reordered definitions or unused allowance");
foreach (var changed in new[] { Shop(add: 2), Shop(groups: "audit,post") })
{
    var next = EntryEffects.Infer(changed, pay, [charge, quote]);
    Check(next.ContractSha256 == baseline.ContractSha256 && next.PackageSha256 != baseline.PackageSha256,
        "implementation change crossed contract boundary");
}
var regrouped = EntryEffects.Infer(Shop(groups: "post,write"), pay);
Check(regrouped.ContractSha256 != baseline.ContractSha256, "changed group set");
Reject(() => regrouped.CheckCeiling([quote, charge]), charge.Name);
var logged = EntryEffects.Infer(Shop(log: true), pay);
Check(logged.ContractSha256 != baseline.ContractSha256 &&
    logged.Operations.Single(o => o.Requirement.Name == "host.Shop.Log").Possible, "unused ordered log");
Reject(() => logged.CheckCeiling([charge, quote]), "host.Shop.Log");
var preserved = EntryEffects.Infer(Shop(callback: true), pay);
Check(preserved.ContractSha256 != baseline.ContractSha256 &&
    preserved.Operations.Single(o => o.Requirement.Name == backup.Name).Sites is [{ Possible: false }],
    "ignored argument lost its link obligation");
Reject(() => preserved.CheckCeiling([charge, quote]), backup.Name);
var choice = EntryEffects.Infer(package, "Shop.Choose");
Check(choice.Operations.Length == 2 && choice.Operations.All(op => op.Sites is [{ Guards.Length: 1, Possible: true }]) &&
    choice.Operations[0].Sites[0].Guards[0] == -choice.Operations[1].Sites[0].Guards[0], "opposite arm guards");
var batch = EntryEffects.Infer(package, "Shop.Batch");
Check(batch.Operations is [{ Requirement.Name: "host.Shop.Log", Sites: [{ Possible: true }] }] &&
    batch.Operations[0].Sites[0].Body != batch.Export, "counted loop summary as a concrete host site");
Check(EntryEffects.Infer(package, "Shop.Clean", []).Operations.IsEmpty, "unrelated export contaminated root");
Reject(() => EntryEffects.Infer(package, "Shop.Adjust"), "private");
Reject(() => EntryEffects.Infer(package, pay, []), "host.Shop.Charge");
Reject(() => baseline.CheckCeiling(default), "list");
Reject(() => baseline.CheckCeiling([charge, quote, quote]), "duplicate");
Reject(() => baseline.CheckCeiling([charge, quote, backup with { Inputs = default }]), "Invalid");
Reject(() => baseline.CheckCeiling([charge, quote, backup with { Effect = (Effect)99 }]), "Invalid");
Reject(() => baseline.CheckCeiling([charge, quote, backup with { Output = "view" }]), "Invalid");
foreach (var change in new[]
{
    quote with { Name = "host.Shop.quote" }, quote with { Inputs = ["text"] },
    quote with { Output = "long" }, quote with { Effect = Effect.Pure }
}) Reject(() => baseline.CheckCeiling([charge, change]), quote.Name);
foreach (var change in new[]
{
    charge with { Resource = "other" }, charge with { Groups = default },
    charge with { Groups = ["post"] }, charge with { Groups = ["post", "write"] }
}) Reject(() => baseline.CheckCeiling([quote, change]), charge.Name);
foreach (var invalid in new[]
{
    charge with { Resource = null }, charge with { Resource = "bad.id" }, charge with { Groups = [] },
    charge with { Groups = ["audit", "audit"] }, charge with { Groups = ["bad.id"] },
    charge with { Groups = default, Resource = "\uD800" }, quote with { Resource = "bank" }, quote with { Groups = ["a"] }
}) Reject(() => baseline.CheckCeiling([invalid]), "receiver");
Reject(() => baseline.CheckCeiling([charge, quote, charge with { Name = "host.Shop.Other", Groups = default }]), "receiver");

// Two paths to one retained definition. A pure external operation is still a
// link obligation. The contract excludes invocation counts and private names.
static NamedPlan Body(string name, params Activity[] steps) => new(name, Plan.Create([.. steps], steps.Length));
static Activity Call(int id, string name) => new(id, Form.Apply, "call." + name, "int", [], [], []);
var shared = Body("Legacy.Shared", new Activity(1, Form.Apply, "host.Callback", "int", [], [], []));
var left = Body("Legacy.Left", Call(1, shared.Name));
var right = Body("Legacy.Right", Call(1, shared.Name));
var diamond = Body("Legacy.Main", Call(1, left.Name), Call(2, right.Name),
    new Activity(3, Form.Apply, "Add", "int", [1, 2], [], []));
var cold = Body(diamond.Name, Call(1, left.Name), new Activity(2, Form.Constant, "Const", "int", [], [], [], Literal: 7));
EntryEffects Legacy(NamedPlan entry) => EntryEffects.Infer(new([shared, left, right, entry], [entry.Name]), entry.Name);
var hot = Legacy(diamond);
Check(hot.Operations is [{ Requirement.Effect: Effect.Pure, Sites: [{ Body: "Legacy.Shared", Slot: 1, Possible: true }] }],
    "diamond duplicated a shared host site");
// Relink the diamond to a helper with the same external operation at
// a new slot. The report must point to the new body, even at the same pin.
var old = new EntryPackage([shared, left, right, diamond], [diamond.Name]);
var moved = Body(shared.Name, new Activity(1, Form.Constant, "Const", "int", [], [], [], Literal: 7),
    new Activity(2, Form.Apply, "host.Callback", "int", [], [], []));
var updated = EntryEffects.Infer(new([moved, left, right, diamond], [diamond.Name], old), diamond.Name);
Check(updated.PackageSha256 != hot.PackageSha256 && updated.ContractSha256 == hot.ContractSha256 &&
    updated.Operations[0].Sites is [{ Body: "Legacy.Shared", Slot: 2, Possible: true }], "stale relink site");
var two = Body(shared.Name, new Activity(1, Form.Apply, "host.Callback", "int", [], [], []),
    new Activity(2, Form.Apply, "host.Callback", "int", [], [], []));
var repeated = EntryEffects.Infer(new([two, left, right, diamond], [diamond.Name], old), diamond.Name);
Check(repeated.ContractSha256 == hot.ContractSha256 &&
    repeated.Operations[0].Sites is [{ Slot: 1, Possible: false }, { Slot: 2, Possible: true }],
    "one requirement must preserve both concrete sites");
var hidden = Legacy(cold);
Check(hidden.Operations is [{ Sites: [{ Possible: false }] }] && hot.ContractSha256 != hidden.ContractSha256,
    "dormant transitive callback or possible-demand change");
Reject(() => hidden.CheckCeiling([]), "host.Callback");

// Same public name, different concrete signatures, effect modes and receivers.
static EntryEffects Surface(string input, string output, Effect mode, string? resource = null)
{
    var entry = Body("Host.Main", new Activity(1, Form.Argument, "Parameter", input, [], [], [], Literal: 0),
        new Activity(2, Form.Apply, "host.Receiver", output, [1], [], [], mode, resource));
    return EntryEffects.Infer(new([entry], [entry.Name]), entry.Name);
}
var signatures = new[]
{
    Surface("int", "int", Effect.Pure), Surface("int", "int", Effect.Read),
    Surface("text", "int", Effect.Read), Surface("int", "text", Effect.Read),
    Surface("int", "int", Effect.Ordered, "one"), Surface("int", "int", Effect.Ordered, "two")
};
Check(signatures.Select(s => s.ContractSha256).Distinct().Count() == signatures.Length, "signature collision");
var pair = Body("Pair.Main", new Activity(1, Form.Argument, "Parameter", "int", [], [], [], Literal: 0),
    new Activity(2, Form.Argument, "Parameter", "text", [], [], [], Literal: 1),
    new Activity(3, Form.Apply, "host.Join", "text", [1, 2], [], [], Effect.Read));
var join = new HostRequirement("host.Join", ["int", "text"], "text", Effect.Read);
var pairEffects = EntryEffects.Infer(new([pair], [pair.Name]), pair.Name, [join]);
Reject(() => pairEffects.CheckCeiling([join with { Inputs = ["text", "int"] }]), "Pair.Main slot 3");
var pureInt = EntryEffects.Infer(Compile("namespace Shop; public int Id(int n) { return n; }"), "Shop.Id");
var pureText = EntryEffects.Infer(Compile("namespace Shop; public text Id(text n) { return n; }"), "Shop.Id");
Check(pureInt.ContractSha256 != pureText.ContractSha256 && pureInt.Operations.IsEmpty && pureText.Operations.IsEmpty,
    "public signature disappeared from host-free contract");
Console.WriteLine($"PASS {checks} concrete entry effect checks");
Console.WriteLine($"PASS {RelinkChecks.Run()} relink checks");
Console.WriteLine($"Shop.Pay contract {baseline.ContractSha256}");
Console.WriteLine($"Shop.Pay package  {baseline.PackageSha256}");
