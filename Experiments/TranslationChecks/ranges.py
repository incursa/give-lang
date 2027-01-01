# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Reload specialized Give text ranges and challenge the ordered graph proof."""
from pathlib import Path
import sys

from check import check, columns, run
from limits import LIBRARY, compare


def exercise(out):
    out.mkdir()

    def emit(name, body, specialized=True):
        source = out / (name + ".gv")
        source.write_text("namespace Probe; " + body, encoding="utf-8")
        flags = ["--specialize"] if specialized else []
        return run("dotnet", LIBRARY, "package", *flags, "--entry", "Probe.main", source)

    def prove(name, body):
        before, after = emit(name, body, False), emit(name, body)
        check(before != after, name)
        report = compare(out, name, before, after)
        check(report["Reason"] == "ordered demand graphs match" and report["DifferentialPairs"], report)
        return before, after

    def changed(name, before, after, argument, left, right):
        w = compare(out, name, before, after, 2)["Witness"]
        if isinstance(argument, str):
            check(w["InputType"] == "text" and w["Input"] is None and w["TextInput"] == argument, w)
        else:
            check(w["Input"] == argument and "TextInput" not in w, w)
        check((w["Before"]["Outcome"], w["After"]["Outcome"]) == (left, right), w)

    def edit(data, old, new):
        check(data.count(old) == 1, old)
        return data.replace(old, new)

    # Omitted end counts scalars. Output Length counts UTF-16 code units.
    live, end = prove("live", """public int main(int n){return Read(1,n);}
private int Read(int m,int n){return if(m==1){Length("a🚀b"[n..])}else{1/0};}""")
    changed("reversed", live, edit(end, b'[2,1,3]', b'[2,3,1]'), 2, "value 1", "Bounds")
    changed("units", live, edit(end, b'"CodePointCount"', b'"Length"'), 3, "value 0", "Bounds")

    receiver, size = prove("receiver", """public int main(int n){return Size(0,Make(n),n);}
private text Make(int n){return if(n==0){"a"}else{"🚀"};}
private int Size(int m,text s,int n){return if(m==0){Length(s[0..n])}else{1/0};}""")
    changed("alias", receiver, edit(size, b'[1,3,2]', b'[1,2,2]'), 1, "value 2", "value 0")

    # This is an ordinary call, despite the spelling.
    _, same = prove("same", """public text main(text s){return CodePointRange(s,1,2);}
private text CodePointRange(text s,int a,int b){return s+"!";}""")
    check(b'"call.Probe.CodePointRange"' in same and b'"CodePointRange"' not in same, "opaque name")

    cut = """public text main(text s){return Cut(1,s);}
private text Cut(int m,text s){return if(m==1){s[..]}else{s[1/0..]};}"""
    text, sliced = prove("slice", cut)
    changed("scalar", text, edit(sliced, b'"CodePointCount"', b'"Length"'), "🚀", "value 🚀", "Bounds")
    check(b'"Div"' in text and b'"Div"' not in sliced, "dormant fault")
    changed("taken", text, emit("taken", cut.replace("Cut(1,", "Cut(0,")), "", "value ", "DivisionByZero")

    def root(expr):
        return "public text main(text s){return " + expr + ";}"

    changed("fault-order", emit("lower", root("s[1/0..2147483647+1]")),
            emit("upper", root("s[2147483647+1..1/0]")), "", "DivisionByZero", "Overflow")
    changed("grouping", emit("grouped", root("s[(2147483647+Length(s))-2147483647..]")),
            emit("plain", root("s[Length(s)..]")), "a", "Overflow", "value ")

    table = """private const int[] Data=Append(Append(int[](),0),1);
public int main(int n){return Length("A🚀B"[Data[n]..^0]);}"""
    a, b = emit("table", table), emit("other", table.replace(",1);", ",2);"))
    check(len(columns(a)) == len(columns(b)) == 1 and columns(a) != columns(b), "changed column")
    changed("column", a, b, 1, "value 3", "value 1")

    # Matching samples cannot justify altered sharing or a changed unsampled arm.
    rare = root("if(Length(s)==77){s[0..1]}else{s[..]}")
    for name, x, y in [
        ("regrouped", root("s[(Length(s)+1)-1..]"), root("s[Length(s)+(1-1)..]")),
        ("rare", rare, rare.replace("..1", "..2")),
        ("sharing", "public text main(text s){var x=s[..];return x+x;}", root("s[..]+s[..]")),
    ]:
        report = compare(out, name, emit(name + "A", x), emit(name + "B", y), 3)
        check(report["Reason"] == "different demand graphs" and report["DifferentialPairs"], report)

    send = "ordered ledger text Send(text s); " + root("Send(s[..])")
    protected = compare(out, "protected", emit("send", send), emit("send2", send.replace("ledger", "book")), 3)
    check(protected["Reason"] == "no host-free root" and protected["DifferentialPairs"] == 0, protected)


if __name__ == "__main__":
    exercise(Path(sys.argv[1]).resolve())
