// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    private static void CheckWordKeys(SourceText index, GiveModule library)
    {
        const string entry = "Weights.main";
        var caller = Load("Weights.gv");
        var direct = new GivePackage([index, caller], entries: [entry]);
        var packed = new GivePackage([caller], modules: [library], entries: [entry]);
        var explicitSource = new SourceText(caller.Text.Replace("AddWord(", "AddWord<Reading>(")
            .Replace("SetWord(", "SetWord<Reading>(").Replace("GetWordOr(", "GetWordOr<Reading>(")
            .Replace("ReplaceWord(", "ReplaceWord<Reading>("), caller.Path);
        var spelled = new GivePackage([explicitSource], modules: [library], entries: [entry]);
        Check(packed.Model.Write().SequenceEqual(direct.Model.Write()) &&
            packed.Model.Write().SequenceEqual(spelled.Model.Write()), "Wide key binding changed across imports");
        const ulong factor = int.MaxValue;
        var weights = new Dictionary<ulong, int> { [0] = 0, [factor] = 44, [factor * 2] = 5,
            [3] = 6, [ulong.MaxValue] = 7, [1UL << 53] = 8, [(1UL << 53) + 1] = 9, [1UL << 63] = 10 };
        foreach (var program in new[] { direct.Model, GiveSpecialization.Apply(packed.Model) })
        {
            var saved = EntryPackage.Read(program.Write());
            var link = saved.Link([entry], [])[entry];
            var r = new EntryRunner(link, (_, _) => throw new Exception());
            var a = new AsyncEntryRunner(link, (_, _, _) => throw new Exception());
            var compiled = CompiledColumns.Compile(saved);
            foreach (ulong key in weights.Keys.Concat(weights.Keys.Select(k => k ^ (1UL << 63)))
                .Concat([1UL, 2UL, uint.MaxValue, factor * 3, ulong.MaxValue - 1]))
            {
                int expected = weights.GetValueOrDefault(key, -1);
                foreach (object answer in new[] { r.RunChecked([key]), r.Run([key]), compiled.RunIntegers([key]),
                    a.RunAsync([key]).GetAwaiter().GetResult(), a.RunCheckedAsync([key]).GetAwaiter().GetResult() })
                    Check(expected.Equals(answer), $"Wrong unsigned key lookup for {key}");
            }
        }

        var programSource = new SourceText("""
            namespace Counts;
            import Indexes;
            public ulong Position(ulong i) {
                var index = EmptyIndex<ulong,ulong>();
                for (var j=0;j<40;j++){
                    var key=(ulong)j*2147483647UL;
                    index=AddWord(index,key,(ulong)j);
                }
                var before=GetWordOr(index,i,1000UL);
                var after=SetWord(index,i,9000UL);
                var place=WordFind(after,i);
                var item=GetWordOr(after,i,1UL/(i-i));
                if (IndexedKeyAt(after,place)!=i || IndexedValueAt(after,place)!=item) {return 0UL;}
                return (ulong)IndexSize(index)*1000000UL+(ulong)IndexSize(after)*10000UL+
                    before*100UL+(ulong)place;
            }
            public int Repeat(ulong i) {
                var first=AddWord(EmptyIndex<ulong,int>(),0UL,0);
                return IndexSize(AddWord(first,i,1));
            }
            public int Missing(ulong i) {
                var first=AddWord(EmptyIndex<ulong,int>(),0UL,0);
                return IndexSize(ReplaceWord(first,i,1));
            }
            """, "Counts.gv");
        var model = new GivePackage([programSource], modules: [library]).Model;
        foreach (var name in new[] { "Counts.Position", "Counts.Repeat", "Counts.Missing" })
        {
            var selected = EntryPackage.Read(new EntryPackage(model.Definitions, [name]).Write());
            var linked = new EntryRunner(selected.Link([name], [])[name], (_, _) => throw new Exception());
            var compiled = CompiledColumns.Compile(selected);
            foreach (var key in Enumerable.Range(0, 44).Select(i => (ulong)i * factor)
                .Concat([1UL, 2UL, 3UL, ulong.MaxValue]))
            {
                foreach (Func<object> run in new Func<object>[] { () => linked.RunChecked([key]),
                    () => linked.Run([key]), () => compiled.RunIntegers([key]) })
                {
                    if (name == "Counts.Position")
                    {
                        ulong pos = key % factor == 0 && key / factor < 40 ? key / factor : 40;
                        ulong total = 40000000 + (pos == 40 ? 410000UL + 100000 : 400000 + pos*100) + pos;
                        Check(total.Equals(run()), "Lost a word key or replaced the original snapshot");
                    }
                    else if ((name == "Counts.Repeat") == (key == 0))
                        Throws<ContractException>(() => run());
                    else Check(run().Equals(key == 0 ? 1 : 2), "Word key collision on conditional insert");
                }
            }
        }
        // A wide key has no lossless int conversion. The original
        // ordinal operation and the private routing function stay distinct.
        Throws<InvalidDataException>(() => new GivePackage([new SourceText(caller.Text
            .Replace("AddWord(", "AddIndexed("), "Weights.gv")], modules: [library], entries: [entry]), "GV2091");
        Throws<InvalidDataException>(() => new GivePackage([new SourceText(caller.Text
            .Replace("Reading(-1)", "Reading(WordCode(label))"), "Weights.gv")], modules: [library], entries: [entry]));
    }
}
