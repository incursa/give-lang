// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;
using Monad.Computation;

internal static class Fixture
{
    internal static EntryPackage Compile(string source, string entry) =>
        EntryPackage.Read(new GivePackage([new(source, "Payment.gv")], entries:[entry]).Model.Write());

    internal static EntryPackage Checkout(int adjustment = 1, bool log = false,
        bool dormant = false, string receiver = "bank", bool extra = false)
    {
        // Pure private definitions retain actual edges. Give expands the local
        // effectful lambda chain, so only its terminal sites survive as slots.
        var layers = string.Concat(Enumerable.Range(1,15).Select(i =>
            $"private int Step{i}(int x){{return Step{i-1}(x);}}\n"));
        var local = string.Concat(Enumerable.Range(1,15).Select(i =>
            $"var f{i}=(int x)=>f{i-1}(x);\n"));
        return Compile($$"""
            namespace Pay;
            read int Quote(int x);
            read int Backup(int x);
            read int Admin(int x);
            ordered {{receiver}}(audit,settle) int Charge(int x);
            ordered journal int Log(int x);
            private int Step0(int x){return x+{{adjustment}};}
            {{layers}}
            private int Keep(int amount,int spare){return amount;}
            public int Checkout(int key) requires (key>0) {
                var f0=(int x)=>Quote(x){{(extra ? "+Admin(x)" : "")}};
                {{local}}
                var amount=Keep(Step15(f15(key)),{{(dormant ? "Backup(key)" : "0")}});
                var posted=Charge(amount);
                {{(log ? "var logged=Log(posted);" : "")}}
                return amount;
            }
            """, Review.Root);
    }

    internal static EntryPackage Callback(string operation="Rate") =>
        Compile($$"""
            namespace Fees;
            read int Rate(int x);
            read int Discount(int x);
            read int Admin(int x);
            public int Compute(int x){return {{operation}}(x);}
            """, Review.Callback);

    internal static HostRequirement Read(string name) => new("host."+name, ["int"], "int", Effect.Read);
    internal static readonly HostRequirement Quote = Read("Pay.Quote"), Rate = Read("Fees.Rate"),
        Discount = Read("Fees.Discount"), Backup = Read("Pay.Backup"), Admin = Read("Pay.Admin"),
        Charge = new("host.Pay.Charge", ["int"], "int", Effect.Ordered, "bank", ["settle","audit"]),
        Log = new("host.Pay.Log", ["int"], "int", Effect.Ordered, "journal");

    internal static Provider Provider(HostRequirement op, string? scope = null, int delta = 0) =>
        new(new(op, scope), Compile("namespace Mock; public int Handle(int x){return x+"+delta+";}",Review.Leaf));

    internal static ImmutableArray<Provider> Providers() =>
        [Provider(Charge,"north.bank"), Provider(Rate,delta:2)];
}

// Deployment configuration belongs to the mock host, outside Give inference.
// A scoped receiver is selected explicitly for each allowed target and resource.
internal sealed record HostPolicy(ImmutableArray<(string Target,string Resource,string Scope)> Receivers)
{
    public void Authorize(string target, HostBinding[] grants)
    {
        if (!Receivers.Any(x=>x.Target==target)) throw new InvalidDataException("Unsupported target.");
        foreach (var g in grants)
            if (g.Contract.Effect == Effect.Ordered && !Receivers.Any(x=>
                x.Target==target && x.Resource==g.Contract.Resource && x.Scope==g.Scope))
                throw new InvalidDataException("Invalid target scope.");
    }
}
