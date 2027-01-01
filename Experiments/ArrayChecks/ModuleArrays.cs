// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class ModuleArrays
{
    // No lexer-specific types, no service-level collection arguments.
    private const string Producer = """
        namespace Measures;
        public record Reading { int value; string label; requires Valid; }
        private bool Valid(int value,string label){return value >= 0;}
        public Reading[] From(int n) {
            if(n == 0){return Reading[]();}
            return Append(Append(Reading[](),Reading(n,"📐")),Reading(9,"mm"));
        }
        public Reading[] Delayed(int n) {
            return Append(Reading[](),Reading(n,FormatInt(1/n)));
        }
        """;
    private const string Receiver = """
        namespace Report;
        import Measures;
        public int Total(Reading[] rows) {
            if(Count(rows)==0){return 7;}
            var copy=ReplaceAt(rows,0,Reading(3,"cm"));
            return rows[0].value+copy[0].value+Length(rows[0].label)+rows[1].value;
        }
        public int Size(Reading[] rows){return Count(rows);}
        public int Second(Reading[] rows){return rows[1].value;}
        public int First(Reading[] rows){return rows[0].value;}
        public int Label(Reading[] rows){return Length(rows[0].label);}
        """;
    private const string Client = """
        namespace Office;
        import Measures;
        import Report;
        public int main(int n){return Total(From(n));}
        public int SizeOf(int n){return Size(Delayed(n));}
        public int FirstOf(int n){return First(Delayed(n));}
        public int LabelOf(int n){return Label(Delayed(n));}
        public int SecondOf(int n){return Second(From(n));}
        """;

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static (ReadOnlyMemory<byte>, string) Saved(byte[] data) => (data, Hash(data));
    private static SourceText File(string text) => new(text, text.Split(';')[0][10..] + ".gv");

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
            checks++;
        }
        void Refuse(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(message, StringComparison.Ordinal))
            {
                checks++;
                return;
            }
            throw new Exception("Expected " + message);
        }

        var a = File(Producer);
        var b = File(Receiver);
        var c = File(Client);
        var first = GiveModule.Create("Measures", [a]);
        byte[] producer = first.Write();
        first = GiveModule.Read(producer, Hash(producer));
        byte[] receiver = GiveModule.CreateWithImports("Report", [b], [first], new()).Write();
        Check(Encoding.UTF8.GetString(producer).Contains("give.module.v43") &&
            Encoding.UTF8.GetString(receiver).Contains("give.module.v44"), "Missing collection versions");
        var separate = GiveModule.Create("ListPrice", [File(
            "namespace ListPrice; read int Offer(int n); public int Quote(int n){return Offer(n);}")]).Write();
        Check(GiveModule.ReadMany([Saved(separate), Saved(receiver), Saved(producer)], new()).Length == 3,
            "Independent module graphs shared capabilities");
        var sealedPair = GiveModule.ReadMany([Saved(receiver), Saved(producer)], new());
        string[] entries = ["Office.main", "Office.SizeOf", "Office.FirstOf", "Office.LabelOf", "Office.SecondOf"];
        var source = new GivePackage([c, a, b], entries: [.. entries]);
        var mixed = new GivePackage([b, c], modules: [first], entries: [.. entries]);
        var packed = new GivePackage([c], modules: sealedPair, entries: [.. entries]);
        Check(packed.Model.Write().SequenceEqual(source.Model.Write()) &&
            mixed.Model.Write().SequenceEqual(source.Model.Write()), "Source and pin disagreement");
        var change = File(Producer.Replace("value >= 0", "value >= 10"));
        var edited = new GivePackage([c, change, b], source, entries: [.. entries]);
        Check(edited.Model.Write().SequenceEqual(new GivePackage([b,c,change], entries: [.. entries]).Model.Write()),
            "Warm validator rebind");
        var changedPin = GiveModule.Create("Measures", [change]).Write();
        Refuse(() => GiveModule.ReadMany([Saved(receiver), Saved(changedPin)], new()), "Stale pin");

        async Task Results(EntryPackage original, int index, int input, object expected)
        {
            var entry = entries[index];
            foreach (var model in new[] { original, GiveSpecialization.Apply(original) })
            {
                var link = EntryPackage.Read(model.Write()).Link([entry], [])[entry];
                var sync = new EntryRunner(link, (_, _) => throw new Exception());
                var asyncRunner = new AsyncEntryRunner(link, (_, _, _) => throw new Exception());
                for (int mode = 0; mode < 4; mode++)
                {
                    object outcome;
                    try
                    {
                        outcome = mode switch
                        {
                            0 => sync.RunChecked([input]),
                            1 => sync.Run([input]),
                            2 => await asyncRunner.RunCheckedAsync([input]),
                            _ => await asyncRunner.RunAsync([input])
                        };
                    }
                    catch (Exception e) when (ScalarRunner.Classify(e) is { } failure) { outcome = failure.ToString(); }
                    Check(expected.Equals(outcome), $"{entry}({input}) mode {mode} expected {expected}, got {outcome}");
                }
            }
        }
        await Results(packed.Model, 0, 0, 7);
        await Results(packed.Model, 0, 5, 19);
        await Results(packed.Model, 0, -1, "Contract");
        await Results(packed.Model, 1, 0, 1);
        await Results(packed.Model, 2, 5, 5);
        await Results(packed.Model, 3, 0, "DivisionByZero");
        await Results(packed.Model, 4, 0, "Bounds");
        await Results(edited.Model, 2, 5, "Contract");
        await Results(source.Model, 2, 5, 5);

        Refuse(() => new GivePackage([a], entries: ["Measures.From"]), "owned scalar");
        Refuse(() => new GivePackage([a], recordEntries: ["Measures.From"]), "GV4011");
        Refuse(() => new GivePackage([a, b, File(Client.Replace("public int main", "read int R(int n); public int main"))]), "GV4011");
        Refuse(() => GiveModule.Link(SyntaxTree.ParseGiveText(c), sealedPair), "GV2130");
        Refuse(() => GiveModule.Create("Measures", [File(Producer.Replace("public record", "private record"))]), "GV4011");
        var bag = GiveModule.Create("Measures", [File(Producer + "public record Bag{Reading[] data;}")]).Write();
        Check(Encoding.UTF8.GetString(bag).Contains("give.module.v45"), "Dormant record field kept flat profile");
        Refuse(() => GiveModule.Create("Measures", [File(Producer + "internal record Bag{Reading[] data;}")]), "GV4011");
        Refuse(() => GiveModule.Create("Measures", [File(Producer + "public int[] Bad(){return int[]();}")]), "GV4011");
        Refuse(() => new GivePackage([a, b, File(Client.Replace("Total(From(n))", "Count(From(n).c0)"))]), "MS5100");
        Refuse(() => new GivePackage([a, b, File(Client.Replace("import Measures;", "") + "private record Reading {int value; string label;}")]), "GV4011");
        Refuse(() => new GivePackage([a, b, File(Client.Replace("Total(From(n))", "Total(Foreign[]())") +
            "private record Foreign{int value;string label;}")]), "MS3058");
        var impostor = File(Producer.Replace("namespace Measures", "namespace Other"));
        Refuse(() => new GivePackage([a, b, impostor, File(Client.Replace("import Measures;", "import Other;"))]), "GV4011");
        byte[] Tamper(byte[] bytes, string old, string changeTo) =>
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(old, changeTo));
        var old = Tamper(producer, "give.module.v43", "give.module.v14");
        Refuse(() => GiveModule.Read(old, Hash(old)), "GV4011");
        var altered = Tamper(receiver, "\"type\":\"Reading[]\"", "\"type\":\"Bogus[]\"");
        Refuse(() => GiveModule.ReadMany([Saved(altered), Saved(producer)], new()), "metadata");
        Console.WriteLine($"PASS {checks} module array checks");
    }
}
