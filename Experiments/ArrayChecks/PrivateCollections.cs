// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static class PrivateCollections
{
    private const string Leaf = """
        private record Piece { int units; requires Positive; }
        private bool Positive(int units) { return units > 0; }
        private record Part { int code; Piece quantity; }
        """;
    private const string Parent = """
        private record Tray { int ticket; Part[] parts; }
        private record Rack { Tray[] trays; int[] flags; }
        """;
    private const string Logic = """
        private Rack[] Store(int n) {
            var q = Piece(n);
            var parts = Append(Part[](),Part(5,q));
            var tray = Tray(3,parts);
            var shelves = Append(Tray[](),tray);
            return Append(Rack[](),Rack(shelves,Append(int[](),11)));
        }
        public int Size(int n) { return Count(Store(n)); }
        public int Read(int n) { return Store(n)[0].trays[0].parts[0].quantity.units; }
        public int CountParts(int n) { return Count(Store(n)[0].trays[0].parts); }
        public int ReadPart(int n) { return Store(n)[0].trays[0].parts[0].code; }
        public int ReadTicket(int n) { return Store(n)[0].trays[0].ticket; }
        public int ReadFlag(int n) { return Store(n)[0].flags[0]; }
        public int Copy(int n) {
            var item = Store(n)[0].trays[0].parts[0].quantity;
            return Count(Append(Piece[](),item));
        }
        public int CheckedIndex(int n) {
            var item = Store(n)[0].trays[0].parts[1].quantity;
            return Count(Append(Piece[](),item));
        }
        public int Caught(int n) { return Recover(Read(n),-7); }
        public int Update(int n) {
            var old = Store(12);
            var saved = old[0].trays;
            var parts = Append(saved[0].parts,Part(7,Piece(n)));
            var added = Append(saved,Tray(4,parts));
            var next = ReplaceAt(old,0,Rack(added,old[0].flags));
            return Count(old[0].trays)*1000 + Count(next[0].trays)*100 +
                   Count(next[0].trays[0].parts)*10 + Count(next[0].trays[1].parts);
        }
        public int Second(int n) {
            var a = Append(Tray[](),Tray(7,Part[]()));
            var t = Store(n)[0].trays[0];
            var b = Append(a,t);
            return b[0].ticket + b[1].parts[0].quantity.units;
        }
        """;

    public static async Task Run()
    {
        int count = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
            count++;
        }

        static SourceText Warehouse(string text) => new("namespace Warehouse;\n" + text,"Warehouse.gv");
        static GiveModule Reload(SourceText source)
        {
            var bytes = GiveModule.Create("Warehouse", [source]).Write();
            return GiveModule.Read(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        var entries = new[] { "Size", "Read", "CountParts", "ReadPart", "ReadTicket", "ReadFlag", "Copy",
            "CheckedIndex", "Caught", "Update", "Second" }.Select(n => "Warehouse." + n).ToArray();
        // Also reverse the order in which specializations encounter array
        // elements. A parent must capture all of its child's validation gates.
        var early = "private int Early(int n){return Count(Append(Piece[](),Piece(n)));}";
        foreach (var code in new[] { Leaf + Parent + Logic + early, Parent + Leaf + early + Logic })
        {
            var library = Warehouse(code);
            var source = new GivePackage([library], entries: [..entries]);
            var pin = Reload(library);
            await BatchRecords.VerifyCases(source.Model, entries, Check,
                (0,0,1), (1,0,"Contract"), (1,8,8), (2,0,1), (3,0,5), (4,0,3), (5,0,11),
                (6,0,"Contract"), (6,8,1), (7,0,"Bounds"), (7,8,"Bounds"), (8,0,-7),
                (8,8,8), (9,0,1212), (9,8,1212), (10,0,"Contract"), (10,8,15), (10,int.MaxValue,"Overflow"));

            var caller = new SourceText("namespace Desk;import Warehouse;public int main(int n){return Copy(n);}", "Desk.gv");
            string[] main = ["Desk.main"];
            var link = new GivePackage([caller], modules: [pin], entries: [..main]);
            var direct = new GivePackage([caller, library], entries: [..main]);
            Check(direct.Model.Write().SequenceEqual(link.Model.Write()), "Private child collection changed under pin");
            var edit = Warehouse(code.Replace("units > 0", "units > 10"));
            var warm = new GivePackage([caller,edit], direct, entries: [..main]);
            var revised = new GivePackage([caller], modules: [Reload(edit)], entries: [..main]);
            Check(warm.Model.Write().SequenceEqual(revised.Model.Write()), "Wrong nested constructor after warm edit");
            await BatchRecords.VerifyCases(warm.Model, main, Check, (0,8,"Contract"), (0,11,1));
            await BatchRecords.VerifyCases(link.Model, main, Check, (0,8,1), (0,0,"Contract"));
        }

        void Refuse(string decl)
        {
            try { Reload(Warehouse(decl)); }
            catch (InvalidDataException e) when (e.Message.Contains("GV2087")) { count++; return; }
            throw new Exception("Unbounded private row accepted");
        }
        var chain = Enumerable.Range(1,RecordLayout.MaxDepth+1)
            .Select(i => $"private record Bag{i} {{ Bag{i-1}[] cells; }}").ToArray();
        foreach (var order in new[] { chain, chain.Reverse().ToArray() })
            Refuse("private record Bag0 { int n; }" + string.Join("\n",order) +
                $"public int Size(){{return Count(Bag{chain.Length}[]());}}");
        Refuse("private record A{B[] items;}private record B{A[] items;}public int Size(){return Count(A[]());}");
        Console.WriteLine($"PASS {count} private nested collection checks");
    }
}
