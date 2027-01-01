// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Compiler;

internal sealed partial class InventoryChecks
{
    private async Task UnaryEquality()
    {
        var locations = new SourceText(Read("typed.Locations.gv"), "Locations.gv");
        var rules = new SourceText("""
            namespace Rules;
            public bool Matches<T>(T a,T b){return a==b;}
            public bool Differs<A>(A a,A b){return a!=b;}
            public bool SameKey<B>(B a,B b){return Matches<B>(a,b);}
            public bool Changed<C>(C a,C b){return !SameKey<C>(a,b);}
            public bool Contains<T>(T[] items,T key){
                for(var i=0;i<Count(items);i++){
                    if(Matches<T>(items[i],key)){return true;}
                }
                return false;
            }
            """, "Rules.gv");
        ImmutableArray<GiveModule> pins = [Pin("Locations", locations), Pin("Rules", rules)];
        SourceText Client(string test) => Caller("namespace Stock;import Rules;import Locations;" +
            "private record Zone{int number;equality(number);}" +
            "public int main(int n){return if(" + test + "){1}else{0};}");
        GivePackage Compare(string test)
        {
            var caller = Client(test);
            var source = new GivePackage([caller, rules, locations], entries: [Entry]);
            var reopened = new GivePackage([caller], modules: pins, entries: [Entry]);
            Check(source.Model.Write().SequenceEqual(reopened.Model.Write()), "Unary source/pin mismatch: " + test);
            return reopened;
        }
        foreach (var test in new[] { "Matches(BinId(n),BinId(7))", "!Differs<BinId>(BinId(n),BinId(7))",
            "!Changed(BinId(n),BinId(7))", "!Changed<BinId>(BinId(n),BinId(7))" })
            await Exercise(test, Compare(test).Model, [0, 7, 8], n => n == 0 ? "Contract" : n == 7 ? 1 : 0);
        foreach (var test in new[] { "Matches(n,7)", "Matches<bool>(n==7,true)",
            "Differs<text>(if(n==7){\"Red\"}else{\"red\"},\"red\")" })
            await Exercise(test, Compare(test).Model, [7, 8], n => n == 7 ? 1 : 0);

        await Exercise("guarded key", Compare("n==0 || Matches(BinId(n),BinId(7))").Model,
            [-1, 0, 7, 8], n => n < 0 ? "Contract" : n is 0 or 7 ? 1 : 0);
        await Exercise("validator first", Compare("Matches(BinId(n),BinId(1/(n-n)))").Model,
            [0, 1], n => n == 0 ? "Contract" : "DivisionByZero");
        await Exercise("division first", Compare("Matches(BinId(1/(n-n)),BinId(n))").Model,
            [0, 1], _ => "DivisionByZero");
        const string find = "Contains(Append(Append(BinId[](),BinId(7)),BinId(9)),BinId(n))";
        await Exercise("stored keys", Compare(find).Model, [0, 7, 8, 9],
            n => n == 0 ? "Contract" : n is 7 or 9 ? 1 : 0, visits: n => n is 0 or 7 ? 1 : 2);
        await Exercise("empty search", Compare("Contains(BinId[](),BinId(n))").Model,
            [0, 7], _ => 0, visits: _ => 0);

        // The caller mentions only Changed. The obligation belongs to Matches
        // and must be rechecked even if only Locations was edited.
        var outer = Client("Changed(BinId(n),BinId(7))");
        var binding = new GivePackage([outer, rules, locations], entries: [Entry]);
        var removed = new SourceText(locations.Text.Replace("equality(number);", ""), locations.Path);
        Reject(() => new GivePackage([outer, rules, removed], binding, entries: [Entry]), "GV2089", "Changed");
        Reject(() => new GivePackage([outer], modules: [pins[1], Pin("Locations", removed)],
            entries: [Entry]), "GV2089", "Changed");

        foreach (var (test, issue, token) in new[]
        {
            ("Changed(ShelfId(n),ShelfId(n))", "GV2089", "Changed"),
            ("false && Changed<ShelfId>(ShelfId(n),ShelfId(n))", "GV2089", "ShelfId"),
            ("Contains(ShelfId[](),ShelfId(n))", "GV2089", "Contains"),
            ("Changed<BinId>(BinId(n),Zone(n))", "MS3058", "Zone(n)"),
            ("Changed(BinId(n),Zone(n))", "GV2084", "Changed")
        })
        {
            var caller = Client(test);
            Reject(() => new GivePackage([caller, rules, locations], entries: [Entry]), issue, token);
            Reject(() => new GivePackage([caller], modules: pins, entries: [Entry]), issue, token);
        }
    }
}
