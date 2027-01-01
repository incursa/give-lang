// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.MapExecution;

internal sealed partial class InventoryChecks
{
    private async Task EqualityChecks()
    {
        const string key = "private record Token{int id;equality(id);requires Valid;}private bool Valid(int id){return id>0;}";
        const string same = "private bool Matches<T,U>(T a,T b){return a==b;}" +
            "private bool Differs<T,U>(U a,U b){return a!=b;}";
        const string start = "namespace Stock;";
        const string main = "public int main(int n){return ";
        GivePackage App(string test, string definitions = key + same) =>
            new([Caller(start + definitions + main + "if(" + test + "){1}else{0};}")], entries: [Entry]);
        foreach (var test in new[] { "Token(n)==Token(7)", "Matches<Token,int>(Token(n),Token(7))",
            "!(Token(n)!=Token(7))", "!Differs<int,Token>(Token(n),Token(7))" })
            await Exercise(test, App(test).Model, [0, 7, 8], n => n == 0 ? "Contract" : n == 7 ? 1 : 0);
        await Exercise("skipped operands", App("n==0 || Token(n)==Token(7)").Model, [-1, 0, 7, 8],
            n => n < 0 ? "Contract" : n is 0 or 7 ? 1 : 0);
        await Exercise("first fault", App("Token(n)==Token(1/(n-n))").Model, [0, 1],
            n => n == 0 ? "Contract" : "DivisionByZero");
        await Exercise("opposite fault", App("Token(1/(n-n))==Token(n)").Model, [0, 1], _ => "DivisionByZero");
        const string twins = "private record Twin{int id;equality(id);}";
        Reject(() => App("Token(n)==Twin(n)", key + twins), "MS3058", "Twin(n)");
        Reject(() => App("Token(n)!=n"), "MS3058", "n");
        Reject(() => App("n==Token(n)"), "MS3058", "n");
        Reject(() => App("Token(n)==Token(n)", key.Replace("equality(id);", "")), "MS5108");
        Reject(() => App("Matches<Token,int>(Token(n),Token(n))", key.Replace("equality(id);", "") + same), "GV2089");
        Reject(() => App("Use<Token,int>(Token(n)).id==1", key + "private T Use<T,U>(T a){return Require(true,a);}"), "GV2084");
        foreach (var fields in new[] { "int id;int other;", "int other;", "bytes id;", "Token id;", "int[] id;" })
            Reject(() => App("n==0", key + "private record Bad{" + fields + "equality(id);}"), "GV2131");
        Reject(() => App("n==0", "private record Dup{int id;equality(id);equality(id);}"), "GV2131");
        Reject(() => App("n==0", "private record Wrap<T>{T id;equality(id);}"), "GV2131");
        Reject(() => App("n==0", "private record Wrap<T>{private T id;equality(id);}"), "GV2131");
        // Both positions used to permit 'equality' as an identifier.
        await Exercise("contextual", App("Box(equality(n)).number.equality==n",
            "private record equality{int equality;}private record Box{equality number;}").Model, [0, 1], _ => 1);
        foreach (var (type, yes, no) in new[] { ("bool","true","false"), ("char","'A'","'a'"),
            ("text","\"Tea\"","\"tea\""), ("ulong","18446744073709551615UL","1UL") })
        {
            var def = $"private record Mark{{{type} code;equality(code);}}";
            var app = App($"Matches<Mark,int>(Mark({yes}),Mark(if(n==0){{{yes}}}else{{{no}}}))", def + same);
            await Exercise("typed " + type, app.Model, [0, 1], n => 1 - n);
        }
        // A checked independent scalar plan and a dependent library declaration.
        var local = Caller(start + key + main + "if(Token(n)==Token(7)){1}else{0};}");
        var binding = DataCompiler.AnalyzeGive(SyntaxTree.ParseGiveText(local));
        var plan = binding.Scalar ?? throw new Exception(string.Join("\n", binding.Diagnostics));
        Check(ScalarRunner.RunChecked(plan, 7).Equals(1) && ScalarRunner.Run(plan, 8).Equals(0), "Scalar equality");
        var tree = SyntaxTree.ParseGiveText(local);
        Check(DataCompiler.BindGive(tree, GiveTextMode.LegacyExpansion).Diagnostics.Any(d => d.Code == "GV2128"),
            "Legacy reader silently accepted record equality.");
        Reject(() => GiveModule.Create("Stock", [Caller(start + "read int Rate(int n);" + key +
            "public int Quote(int n){return Rate(n);}")]), "GV2131");
        var source = Caller("namespace Stock;import Length;" + key + "public int Price(int n){return " +
            "if(Token(n)==Token(7)){ToTenths(Inches(1))}else{0};}");
        var units = Pin("Length", length);
        var module = GiveModule.CreateWithImports("Stock", [source], [units], new());
        Profile(module, "give.module.v40", units);
        Reject(() => Reopen(Change(module.Write(), "give.module.v40", "give.module.v22"), units.Write()), "GV2131");
        var modules = Reopen(module.Write(), units.Write());
        Check(modules[0].Write().SequenceEqual(module.Write()), "Dependent equality round trip.");
        var client = new SourceText("namespace User;import Stock;public int main(int n){return Price(n);}", "User.gv");
        const string user = "User.main";
        var withPins = new GivePackage([client], modules: modules, entries: [user]);
        var fromSource = new GivePackage([client, source, length], entries: [user]);
        Check(fromSource.Model.Write().SequenceEqual(withPins.Model.Write()), "Dependent equality rebind.");
        await Exercise("private equality", withPins.Model, [0, 7, 8], n => n == 0 ? "Contract" : n == 7 ? 254 : 0, user);

        // A same-spelled, same-shaped private record belongs to the consumer.
        // The imported helper's equality permission cannot leak to it.
        var shadow = new SourceText("namespace User;import Stock;" + key.Replace("equality(id);", "") + same +
            main + "if(Matches<Token,int>(Token(n),Token(7))){Price(n)}else{0};}", "User.gv");
        Reject(() => new GivePackage([shadow], withPins, modules: modules, entries: [user]), "GV2089");
        await UnaryEquality();
    }
}
