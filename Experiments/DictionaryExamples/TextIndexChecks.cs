// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    [GiveRecord("Words.Word")] private readonly record struct Word(string Text);
    [GiveRecord("Words.Usage")] private readonly record struct Usage(Word Word, int Count);

    private static void CheckTextIndex(SourceText index, GiveModule library, bool large)
    {
        var source = Load("Words.gv");
        var caller = Load("Tally.gv");
        var image = GiveModule.CreateWithImports("Words", [source], [library], new()).Write();
        var pins = GiveModule.ReadMany([(image, Pin(image)), (library.Write(), Pin(library.Write()))], new());
        var app = new GivePackage([caller], modules: pins, entries: ["Tally.main"]);
        var direct = new GivePackage([caller, source, index], entries: ["Tally.main"]);
        var expanded = new SourceText(source.Text.Replace("GetNameOr(", "GetNameOr<int>(")
            .Replace("SetName(", "SetName<int>("), source.Path);
        var spelled = new GivePackage([caller, expanded], modules: [library], entries: ["Tally.main"]);
        Check(app.Model.Write().SequenceEqual(direct.Model.Write()) &&
            app.Model.Write().SequenceEqual(spelled.Model.Write()), "Source, pin or inferred text key changed the application");
        foreach (var original in new[] { direct.Model, GiveSpecialization.Apply(app.Model) })
        {
            var model = EntryPackage.Read(original.Write());
            var entry = model.Link(["Tally.main"], [])["Tally.main"];
            var runner = new EntryRunner(entry, (_, _) => throw new Exception("Unexpected host"));
            var pending = new AsyncEntryRunner(entry, (_, _, _) => throw new Exception("Unexpected host"));
            foreach (var (key, expected) in new[] { ("Aa",3), ("BB",2), ("",1), ("aa",0), ("Å",1),
                       ("A\u030A",1), ("Total",1), ("total",1), ("TOTAL",0), ("𐐷",1), ("𐐏",0) })
            {
                foreach (var result in new[] { runner.Run([key]), runner.RunChecked([key]),
                    pending.RunAsync([key]).GetAwaiter().GetResult(), pending.RunCheckedAsync([key]).GetAwaiter().GetResult() })
                    Check(result.Equals(expected), "Wrong count for " + key);
            }
        }

        var pair = GivePackage.BindComponent<Word[], Usage[]>("Words.CountWords", [source, index]);
        var sealedIndex = GivePackage.BindComponent<Word[], Usage[]>("Words.CountWords", [source], [library]);
        string[] keys = ["Aa","BB","","\0","a","a\0","A","Å","A\u030A","𐐷","\r","\r\n","\n","\U0010FFFF"];
        // Each block of two has the same length and rolling code. All
        // permutations land together before and after every resize.
        static string Collision(int i) => string.Concat(Enumerable.Range(0, 6)
            .Select(bit => (i & (1 << bit)) == 0 ? "Aa" : "BB"));
        foreach (var input in new[]
        {
            System.Array.Empty<Word>(),
            keys.Concat(keys.Reverse()).Select(k => new Word(k)).ToArray(),
            Enumerable.Range(0, 64).Concat(Enumerable.Range(0, 37).Reverse()).Select(i => new Word(Collision(i))).ToArray(),
            Enumerable.Range(0, 513).Select(i => new Word($"name{(i * 37) % 257}:𐐷")).ToArray()
        })
        {
            var expected = input.GroupBy(w => w).Select(g => new Usage(g.Key, g.Count())).ToArray();
            long? cost = null;
            foreach (var program in new[] { pair, sealedIndex })
            foreach (bool reference in new[] { true, false })
            {
                long visits = 0;
                var actual = program.TryRun(input, reference, iterations:
                    new(200000, e => { if (e.Phase == IterationPhase.Visit) visits++; }), callLimit: 200000);
                cost ??= visits;
                Check(actual is ScalarResult<Usage[]>.Success ok && ok.Value.SequenceEqual(expected) && cost == visits,
                    "Wrong name, insertion order, value or visit count");
                if (visits == 0 || input.Length != keys.Length * 2) continue;
                Throws<IterationLimitException>(() => program.TryRun(input, reference, iterations: new(visits - 1)));
                var saved = ((ScalarResult<Usage[]>.Success)actual).Value;
                var old = input[0];
                input[0] = new("fresh");
                Check(program.TryRun(input, reference) is ScalarResult<Usage[]>.Success edit &&
                    edit.Value[0].Word.Text == "fresh" && saved.SequenceEqual(expected), "Request broke snapshot ownership");
                input[0] = old;
            }
        }
        CheckTextOperations(index, library);
        CheckRepeatedNames(index, library, large);
        if (!large) return;
        var rows = Enumerable.Range(0, 4096).Select(i => new Word($"part_{i}_𐐷")).ToArray();
        foreach (bool reference in new[] { true, false })
        {
            var result = sealedIndex.TryRun(rows, reference, iterations: new(1000000), callLimit: 500000);
            Check(result is ScalarResult<Usage[]>.Success ok && ok.Value.SequenceEqual(rows.Select(w => new Usage(w, 1))),
                "Large name index regression");
        }
        Console.WriteLine($"PASS {rows.Length} distinct text keys in both modes");
    }

    private static void CheckTextOperations(SourceText index, GiveModule library)
    {
        var app = new SourceText("""
            namespace Names;
            import Indexes;
            private record Rate { int cents; }
            private int TextCode(string key) { return 100; }
            private int Bucket(int code,int width) { return 200; }
            private IndexedDictionary<string,Rate> Load() {
                var d = AddName(EmptyIndex<string,Rate>(), "Aa", Rate(0));
                return AddName(d, "BB", Rate(8));
            }
            private const IndexedDictionary<string,Rate> Rack = Load();
            public int Query(string key) {
                var copy = ReplaceName(Rack,"BB",Rate(15));
                var newer = SetName(copy,"Aa",Rate(7));
                var a = GetNameOr(Rack,key,Rate(1/0));
                var b = GetNameOr(copy,key,Rate(1/0));
                var c = GetNameOr(newer,key,Rate(1/0));
                return a.cents+b.cents+c.cents+TextCode(key)+Bucket(0,0)+NameFind(newer,key);
            }
            public int Duplicate(string key) {
                return IndexSize(AddName(Rack,key,Rate(10)));
            }
            public int Missing(string key) {
                return IndexSize(ReplaceName(Rack,key,Rate(10)));
            }
            public int Empty(int n) {
                var absent = if (n == 0) { 1/n } else { 1 };
                return NameFind(EmptyIndex<string,int>(), FormatInt(absent));
            }
            """, "Names.gv");
        var direct = new GivePackage([index, app]);
        var pinned = new GivePackage([app], modules: [library]);
        Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()), "Record-valued name lookup changed");
        foreach (var plan in new[] { direct.Model, GiveSpecialization.Apply(pinned.Model) })
        {
            var model = EntryPackage.Read(plan.Write());
            var runners = model.Link(model.Exports, []).ToDictionary(e => e.Key, e =>
                new EntryRunner(e.Value, (_, _) => throw new Exception("Unexpected host")));
            foreach (bool reference in new[] { true, false })
            {
                object Invoke(string op, object value)
                {
                    var r = runners["Names." + op];
                    return reference ? r.RunChecked([value]) : r.Run([value]);
                }
                Check(Invoke("Query", "Aa").Equals(307), "Wrong snapshot for zero");
                Check(Invoke("Query", "BB").Equals(339), "Wrong snapshot for collision");
                Throws<DivideByZeroException>(() => Invoke("Query", "xx"));
                Throws<ContractException>(() => Invoke("Duplicate", "Aa"));
                Throws<ContractException>(() => Invoke("Missing", "aa"));
                Check(Invoke("Duplicate", "aa").Equals(3), "Wrong new size");
                Check(Invoke("Missing", "BB").Equals(2), "Wrong replacement size");
                Check(Invoke("Empty", 0).Equals(-1), "An empty map demanded its key");
            }
        }
        var wrong = new SourceText(app.Text.Replace("NameFind(newer,key)", "IndexFind(newer,key)"), app.Path);
        Throws<InvalidDataException>(() => new GivePackage([wrong], modules: [library]));
    }
}
