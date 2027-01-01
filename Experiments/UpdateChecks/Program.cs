// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

Console.WriteLine($"PASS {Values.Run()} writable value checks");
Console.WriteLine($"PASS {Adversaries.Run()} writable caller checks");
Console.WriteLine($"PASS {CallbackUpdateChecks.Run()} writable callback checks");

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new InvalidDataException(why);
    checks++;
}

void MustReject(Func<GivePackage> build, string code)
{
    try { _ = build(); }
    catch (InvalidDataException error) when (error.Message.Contains(code, StringComparison.Ordinal))
    {
        checks++;
        return;
    }
    throw new Exception($"Accepted an invalid update, expected {code}");
}

void Run(GivePackage source, string name, int argument, int expected)
{
    var bytes = source.Model.Write();
    var model = EntryPackage.Read(bytes);
    Check(bytes.SequenceEqual(model.Write()), "Update package changed during readback");
    Check(model.Exports.SequenceEqual([name]) && model.Analyze(name).Requirements.IsEmpty, "Unexpected service surface");
    var reader = new EntryRunner(model.Link([name], [])[name], (_, _) => throw new Exception("Unexpected host"));
    Check(reader.RunChecked([argument]).Equals(expected), "Wrong checked result");
    Check(reader.Run([argument]).Equals(expected), "Wrong prepared result");
}

// Both slots have the same value type and the function's lowered result is
// unchanged. Changing just the writable slot must invalidate previous callers.
foreach (bool method in new[] { false, true })
foreach (bool pinned in new[] { false, true })
{
    var left = method
        ? "public record Box{int x;mut operation void Add(Box b){self=Box(self.x+b.x);}}"
        : "public void Add(mut int a,int b){a=a+b;}";
    var right = method
        ? "public record Box{int x;operation void Add(mut Box b){b=Box(self.x+b.x);}}"
        : "public void Add(int a,mut int b){b=a+b;}";
    var previous = method
        ? "var a=Box(x);var b=Box(3);mut a.Add(b);return a.x*10+b.x;"
        : "var a=x;var b=3;Add(mut a,b);return a*10+b;";
    var corrected = previous.Replace("mut a.Add(b)", "a.Add(mut b)").Replace("Add(mut a,b)", "Add(a,mut b)");

    GivePackage Compile(string declaration, string body, GivePackage? old = null)
    {
        var lib = new SourceText("namespace Library;" + declaration, "Lib.gv");
        var client = new SourceText("namespace Client;import Library;public int Cost(int x){" + body + "}", "Client.gv");
        if (!pinned) return new([lib, client], old);
        var bytes = GiveModule.Create("Library", [lib]).Write();
        var module = GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return new([client], old, modules: [module]);
    }

    var initial = Compile(left, previous);
    Run(initial, "Client.Cost", 8, 113);
    MustReject(() => Compile(right, previous, initial), "GV2093");
    MustReject(() => Compile(right, previous), "GV2093");
    var revised = Compile(right, corrected, initial);
    Run(revised, "Client.Cost", 8, 91);
    Check(revised.Model.Write().SequenceEqual(Compile(right, corrected).Model.Write()), "Stale caller after repair");
    MustReject(() => Compile(left, corrected, revised), "GV2093");
    Run(initial, "Client.Cost", 8, 113);
}

// Keep a closed update out of the service graph. Recompute it on a body-only
// dependency edit, even when the updater and wrapper signatures stay the same.
var pricing = new SourceText("""
    namespace Shop;
    import Rates;
    private int Build(){var value=4;Adjust(mut value);return value;}
    private const int Price=Build();
    public int Total(int units){return Price*units;}
    """, "Shop.gv");
GivePackage Price(int extra, GivePackage? old = null) => new([
    new SourceText($"namespace Rates;public void Adjust(mut int x){{x=x+{extra};}}", "Rates.gv"), pricing
], old);
var shop = Price(1);
var edited = Price(2, shop);
Run(shop, "Shop.Total", 3, 15);
Run(edited, "Shop.Total", 3, 18);
Check(edited.Model.Write().SequenceEqual(Price(2).Model.Write()), "Stale build result");
Check(edited.Model.Definitions.All(d => d.Name is not ("Rates.Adjust" or "Shop.Build")), "Deployed a build-only write");

// A producer must explicitly own its local. A mut function is never a
// callback, even if its lowered signature happens to be int -> int.
foreach (string declaration in new[]
{
    "FrozenArray Data=FreezeArray(2,Adjust)",
    "FrozenSet Data=FreezeSet(2,Adjust)",
    "FrozenMap Data=FreezeMap(2,Adjust,Index)",
    "FrozenMap Data=FreezeMap(2,Index,Adjust)"
})
{
    string text = $"namespace Rows;private const {declaration};" +
        "private void Adjust(mut int x){x=x+1;}private int Index(int i){return i;}" +
        "public int main(int x){return Count(Data);}";
    using var output = new MemoryStream();
    var refused = DataCompiler.FreezeCollections(SyntaxTree.ParseGiveText(new(text, "Rows.gv")), output);
    Check(refused.Diagnostics is [{ Code: "GV2088" }] && refused.Query == null &&
          refused.Index == null && output.Length == 0, $"Exposed updater via {declaration}");
    var valid = text.Replace("Index(int i){return i;}", "Index(int i){var x=i;Adjust(mut x);return x;}")
        .Replace(declaration, declaration.Replace("Adjust", "Index"));
    var published = DataCompiler.FreezeCollections(SyntaxTree.ParseGiveText(new(valid, "Rows.gv")), output);
    Check(published.Diagnostics.IsEmpty && published.Query != null && published.Index != null && output.Length > 0,
        $"Rejected a producer owning its local in {declaration}: {string.Join(", ", published.Diagnostics)}");
}
Console.WriteLine($"PASS {checks} update rebinding, service, constant and table checks");
