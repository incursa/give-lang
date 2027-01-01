// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static partial class Corpus
{
    private static IEnumerable<Probe> NestedRecords()
    {
        const string token = "private record Token{int kind;} ";
        const string frame = "private record Frame{Token token;int seen;} ";
        const string layout = token + frame;
        Sample[] kinds = [new(int.MinValue, int.MinValue), new(-7, -7), new(0, 0), new(42, 42)];
        var value = Good("record/nested", layout + Return("Frame(Token(n),7).token.kind"), kinds);
        yield return value;
        yield return Bad(value, "outer", ".token.kind", ".@missing@.kind", "MS5100");
        yield return Bad(value, "inner", ".token.kind", ".token.@missing@", "MS5100");
        yield return Bad(value, "scalar", "Frame(Token(n),7)", "Frame(@n@,7)", "MS5108");
        yield return Bad(value, "result", "Frame(Token(n),7).token.kind", "@Frame(Token(n),7).token@", "MS5109");

        yield return Good("record/grouped", layout +
            Return("((Frame((Token(n)),7)).token).kind"), kinds);
        yield return Good("record/locals", layout + Body(
            "var item=Token(n);var f=Frame(item,7);var saved=f.token;return saved.kind;"), kinds);
        yield return Good("record/forward", Return("Unpack(Wrap(n)).kind") +
            " private Token Unpack(Frame f){return f.token;} " +
            "private Frame Wrap(int k){return Frame(Token(k),7);} " + frame + token, kinds);

        var nominal = Good("record/nominal", layout + "private record Tag{int kind;} " +
            Return("Frame(Token(n),7).token.kind"), kinds);
        yield return nominal;
        yield return Bad(nominal, "same-shape", "Frame(Token(n),7)", "Frame(@Tag(n)@,7)", "MS5108");
        yield return Good("record/generic", layout + Id + Return("Id(Frame(Token(n),7)).token.kind"), kinds,
            new Substitution("Id(Frame(Token(n),7))", "Frame"));
        yield return Good("record/generic-field", layout + Id + Return("Id(Frame(Token(n),7).token).kind"), kinds,
            new Substitution("Id(Frame(Token(n),7).token)", "Token"));
        yield return Good("record/closed-field", token +
            "private record Box<T>{T item;} private record Parcel{Box<Token> content;} " + Id +
            Return("Id(Parcel(Box<Token>(Token(n))).content).item.kind"), kinds,
            new Substitution("Id(Parcel(Box<Token>(Token(n))).content)", "Box<Token>"));

        var read = Good("record/scoped", layout + Body(
            "var read=(Frame f)=>f.token.kind;return read(Frame(Token(n),7));"), kinds);
        yield return read;
        yield return Bad(read, "argument", "read(Frame(Token(n),7))", "read(@Token(n)@)", "MS3058");

        // The selected field may fail. Neither sibling evaluation nor construction
        // of the unselected record should force another division.
        yield return Good("record/demand", layout + Body(
            "var f=Frame(Token(24/n),15/(n-1));return if(n==0){f.seen}else{f.token.kind};"),
            [new(0, -15), new(1, 24), new(4, 6), new(-4, -6)]);
        yield return Good("record/choice", layout +
            Return("(if(n<0){Frame(Token(9),1/0)}else{Frame(Token(24/n),0)}).token.kind"),
            [new(-1, 9), new(0, 0, 2), new(4, 6)]);

        yield return Good("record/version", layout + Body(
            "var f=Frame(Token(n),0);var before=f;f=Frame(Token(f.token.kind+1),1);" +
            "return before.token.kind*10+f.token.kind;"),
            [new(-1, -10), new(0, 1), new(3, 34), new(int.MaxValue, 0, 1)]);
        var carried = Good("record/loop", layout + Body(
            "var r=Frame(Token(2),0);for(var i=0;i<n;i++){r=Frame(Token(r.token.kind+i),r.seen+1);}" +
            "return r.token.kind*10+r.seen;"), [new(-1, 20), new(0, 20), new(1, 21), new(3, 53), new(4, 84)]);
        yield return carried;
        yield return Bad(carried, "payload", "Token(r.token.kind+i)", "@r.token.kind+i@", "MS5108");

        const string page = token + "private record Batch{Token[] items;} private record Page{Batch data;} ";
        const string load = "Page(Batch(Append(Token[](),Token(8)))).data.items[n]";
        Sample[] index = [new(0, 8), new(1, 0, 3), new(-1, 0, 3)];
        var lookup = Good("record/array", page + Return(load + ".kind"), index);
        yield return lookup;
        yield return Bad(lookup, "index-type", "items[n]", "items[@true@]", "GV2032");
        yield return Good("record/array-inferred", page + Id + Return("Id(" + load + ").kind"), index,
            new Substitution("Id(" + load + ")", "Token"));
        yield return Good("record/text", "private record Label{string value;} private record Word{Label text;} " +
            Return("CodePointAt(Word(Label(\"A🎸B\")).text.value,n)"),
            [new(0, 65), new(1, 0x1F3B8), new(2, 66), new(3, 0, 3)]);

        // Layout cycles must be diagnosed even when the entry never constructs one.
        var single = Good("record/layout", "private record Node{int next;} " + Return("n+1"),
            [new(0, 1), new(2, 3)]);
        yield return single;
        yield return Bad(single, "cycle", "Node{int next;}", "@Node@{Node next;}", "GV2004");
        var pair = Good("record/dependency", "private record Entry{Leaf token;} private record Leaf{int part;} " +
            Return("n+1"), [new(0, 1), new(2, 3)]);
        yield return pair;
        yield return Bad(pair, "cycle", "Entry{Leaf token;} private record Leaf{int part;}",
            "@Entry@{Leaf token;} private record Leaf{Entry part;}", "GV2004");
    }
}
