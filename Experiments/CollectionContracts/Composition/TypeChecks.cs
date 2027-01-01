// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class Checks
{
    private static void TypeChecks()
    {
        var dictionary = Load("Dictionary");
        var keys = GiveModule.Create("Collections", [dictionary]);
        var caller = new SourceText("""
            namespace Codes;
            import Collections;
            import Give.Sequences;
            private record Code { string value; equality(value); }
            public int Read(string key, int at) {
                var first = Add(Empty<Code, List<int>>(), Code("A"), AddLast(NewList<int>(), 0));
                var next = Add(first, Code("a"), AddLast(NewList<int>(), 9));
                var revised = Replace(next, Code(key), AddLast(GetOr(next, Code(key), NewList<int>()), 7));
                return ItemAt(GetOr(revised, Code(key), NewList<int>()), at);
            }
            """, "Codes.gv");
        var model = Compile([caller], [dictionary, Sequences], [keys, Lists], ["Codes.Read"]);
        var reader = Runner(model, "Codes.Read");
        foreach (bool reference in new[] { true, false })
        {
            object Read(string name, int at) => reference ? reader.RunChecked([name, at]) : reader.Run([name, at]);
            Check(Read("A", 0).Equals(0) && Read("a", 0).Equals(9), "Keys lost case or a stored zero");
            Check(Read("A", 1).Equals(7) && Read("a", 1).Equals(7), "Updated the wrong list");
            Throws<ContractException>(() => Read("missing", 0));
            Throws<ArgumentOutOfRangeException>(() => Read("A", 2));
        }

        // Compile each bad use on its own so one diagnostic cannot mask another.
        const string plain = "private record Key { int id; }";
        const string comparable = "private record Key { int id; equality(id); }";
        const string distinct = "private record Item { int id; } private record Other { int id; }";
        (string code, string declaration, string body)[] invalid =
        [
            ("GV2089", plain, "return IndexFind(EmptyIndex<Key,int>(), Key(1));"),
            ("GV2091", comparable, "return EntryValue(OpenIndexed(EmptyIndex<Key,int>(), Key(1)));"),
            ("GV2091", "", "return IndexFind(EmptyIndex<long,int>(), 1L);"),
            ("GV2131", "private record Key { int a; int b; equality(a); }", "return 1;"),
            ("GV2132", "private record Key { long id; equality(id); ordinal(id); }", "return 1;"),
            ("MS5108", "", "return NameFind<int>(EmptyIndex<string,int>(), 1);"),
            ("MS3058", "", "return EntryValue<int,int>(OpenName(EmptyIndex<string,int>(), \"x\"));"),
            ("MS3058", "", "return Written(WriteRange<int>(NewBuffer<int>(), NewList<string>()));"),
            ("MS3058", "", "return ListCount(FromArray<int>(string[]()));"),
            ("MS3058", "", "return ListCount(AddRange<int>(NewList<string>(), NewList<int>()));"),
            ("MS3058", distinct, "return Depth(Push<Item>(Empty<Item>(), Other(1)));"),
            ("MS3058", distinct, "return ListCount(SetItem<Item>(NewList<Item>(), 0, Other(1)));"),
            ("MS3058", distinct, "return Depth(ReplaceTop<Item>(Empty<Item>(), Other(1)));"),
            ("MS5108", "", "return PeekAt<int>(Empty<int>(), \"0\");"),
            ("GV2090", "", "return Count(NewList<int>().values);"),
            ("GV2090", "", "return NewBuffer<int>().count;"),
            ("GV2090", "", "return Count(Empty<int>().values);"),
            ("GV2090", "", "return OpenIndexed(EmptyIndex<int,int>(), 7).row;"),
            ("GV2090", "", "return ListCount(List<int>(int[](), 10));")
        ];
        var pins = GiveModule.ReadMany([Pin(Lists), Pin(Stacks), Pin(Indexes)], new());
        foreach (var (code, declaration, body) in invalid)
        {
            var source = new SourceText($$"""
                namespace Invalid;
                import Give.Sequences;
                import Give.Stacks;
                import Indexes;
                {{declaration}}
                public int main() { {{body}} }
                """, "Invalid.gv");
            Throws<InvalidDataException>(() => new GivePackage([source, Sequences, Stack, Index]), code);
            Throws<InvalidDataException>(() => new GivePackage([source], modules: pins), code);
        }
    }
}
