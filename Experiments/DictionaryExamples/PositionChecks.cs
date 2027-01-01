// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;
using Monad.Computation;
using Monad.MapExecution;

internal static partial class IndexedChecks
{
    // A position comes from the chosen snapshot. A subsequent insert can
    // resize the chain table without moving any existing row.
    private static void CheckPositionEdits(SourceText index, GiveModule library)
    {
        var source = new SourceText("""
            namespace Ticket;
            import Indexes;

            private int Code(int i) { return i * 17; }

            public int Rate(int position, int cost, int denominator, int mode) {
                var book = EmptyIndex<string,int>();
                book = AddName(book, "Aa", 4);
                book = AddName(book, "BB", 9);
                for (var j=2;j<17;j++) {
                    book = AddName(book, FormatInt(j), Code(j));
                }
                var edited = ReplaceIndexedAt(book, position, cost/denominator);
                if (mode == 0) { return IndexSize(edited); }
                if (mode == 1) { return NameFind(edited,"BB"); }
                if (mode == 2) { return GetNameOr(edited,"Aa", -1); }
                if (mode == 3) { return IndexedValueAt(edited,position); }
                var key = IndexedKeyAt(book,position);
                return GetNameOr(book,key,-1) * 10000 + GetNameOr(edited,key,-1);
            }
            ""","Ticket.gv");
        const string name = "Ticket.Rate";
        var direct = new GivePackage([index,source],entries:[name]);
        var pinned = new GivePackage([source],modules:[library],entries:[name]);
        Check(direct.Model.Write().SequenceEqual(pinned.Model.Write()), "Positional edits changed under a pin");
        foreach (var program in new[] { pinned.Model, GiveSpecialization.Apply(direct.Model) })
        {
            var saved = EntryPackage.Read(program.Write());
            var link = saved.Link([name], [])[name];
            var run = new EntryRunner(link, (_,_) => throw new Exception());
            var compiled = CompiledColumns.Compile(saved);
            foreach (int position in new[] { int.MinValue,-1,0,1,2,7,16,17,int.MaxValue })
            foreach (int mode in Enumerable.Range(0,5))
            {
                int original = position switch { 0 => 4, 1 => 9, >=2 and <17 => position*17, _=>0 };
                int expected = mode switch { 0=>17, 1=>1, 2=>position==0?31:4, 3=>31, _=>original*10000+31 };
                foreach (var invoke in new Func<int,object>[] {
                    divisor => run.RunChecked([position,62,divisor,mode]),
                    divisor => run.Run([position,62,divisor,mode]),
                    divisor => compiled.Run([position,62,divisor,mode]) })
                {
                    if (mode == 4 && position is < 0 or >= 17)
                    {
                        // Reading the old key precedes the replacement on this path.
                        Throws<ArgumentOutOfRangeException>(() => invoke(2));
                        Throws<ArgumentOutOfRangeException>(() => invoke(0));
                    }
                    else if (position is < 0 or >= 17)
                    {
                        Throws<ContractException>(() => invoke(2));
                        Throws<ContractException>(() => invoke(0));
                    }
                    else
                    {
                        Check(invoke(2).Equals(expected), "Wrong positional update, collision or snapshot");
                        if (mode < 2) Check(invoke(0).Equals(expected), "Key lookup demanded a replacement value");
                        else Throws<DivideByZeroException>(() => invoke(0));
                    }
                }
            }
        }
    }
}
