// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal static partial class BuilderChecks
{
    private static void Types()
    {
        var index = Source("IndexedDictionary");
        var forest = Source("Forest");
        var names = Source("NameTable");
        var pins = GiveModule.ReadMany([
            Pin(GiveModule.Create("Indexes", [index])),
            Pin(GiveModule.Create("Give.Forests", [forest])),
            Pin(GiveModule.Create("Give.NameTables", [names]))], new());

        const string distinct = "private record A { int id; } private record B { int id; }";
        (string code, string declarations, string use)[] invalid =
        [
            ("GV2089", distinct, "return Lookup(NewNames<A,int>(), A(1));"),
            ("GV2089", distinct, "return LocalCount(DefineName(NewNames<A,int>(), A(1), 0));"),
            ("GV2089", distinct, "return EntryPosition(OpenIndexed(EmptyIndex<A,int>(), A(1)));"),
            ("MS3058", distinct, "return NodeCount(AppendNode<A>(NewForest<A>(), B(1), 0));"),
            ("MS3058", distinct, "return RootCount(AppendSubtree<A>(NewForest<A>(), NewForest<B>(), 0));"),
            ("MS3058", distinct, "return RootCount(ReplaceSubtree<A>(NewForest<A>(), 0, NewForest<B>(), 0));"),
            ("MS3058", distinct, "return LocalCount(ReplaceLocal<int,A>(NewNames<int,A>(), 0, B(1)));"),
            ("MS3058", distinct, "return EntryPosition(EnsureEntry<int,A>(OpenIndexed(EmptyIndex<int,A>(), 1), B(1)));"),
            ("MS5108", "", "return ChildAt<int>(NewForest<int>(), 0, \"0\");"),
            ("MS5108", "", "return NameLevel<string,int>(NewNames<string,int>(), 1);"),
            ("GV2090", "", "return NewNames<int,int>().count;"),
            ("GV2090", "", "return Count(NewNames<int,int>().starts);"),
            ("GV2090", "", "return NewForest<int>().count;"),
            ("GV2090", "", "return Count(NewForest<int>().children);"),
            ("GV2090", "", "return EntryTable(OpenIndexed(EmptyIndex<int,int>(), 1)).keys[0];"),
            ("GV2090", "", "return RootCount(Forest<int>(int[](),int[](),int[](),int[](),int[](),7));")
        ];
        // One bad use per compilation, through editable declarations and pins.
        foreach (var (code, declarations, use) in invalid)
        {
            var app = new SourceText($$"""
                namespace Refusal;
                import Indexes;
                import Give.Forests;
                import Give.NameTables;
                {{declarations}}
                public int main() { {{use}} }
                """, "Refusal.gv");
            Reject<InvalidDataException>(() => new GivePackage([app, index, forest, names]), code);
            Reject<InvalidDataException>(() => new GivePackage([app], modules: pins), code);
        }
    }
}
