// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// Deliberately mix optional demand with checked arithmetic, Unicode scalars,
// tail calls and nested record publication. Each bad edit has a working twin.
internal static partial class Corpus
{
    private static Call Contract(params int[] args) => new(args, 4, 0);
    private static Call InvalidValue(params int[] args) => new(args, 5, 0);

    internal static IEnumerable<Edit> Optionals()
    {
        const string main = "public int main(int n){return ";
        const string bundle = "record Box{int v;int f;}record Bundle{Box a;Box b;}";
        const string capture = "Attempt(Bundle(Box(Require(n>=0,n+1),(int)Optional(n!=0,(char)n).value),Box(1/n,3<<n)))";

        yield return Change("option-visibility", "IntOption F(int n){return Optional(n!=0,7/n);}" + main + "F(n).value;}",
            [Value(0, 0), Value(-7, -1), Value(3, 2), Value(0, Max)],
            ("public", "GV4011", "IntOption F", "public #IntOption F"),
            ("internal", "GV4011", "IntOption F", "^internal #IntOption F"),
            ("type", "MS3058", "Optional(n!=0,7/n)", "#Optional(n!=0,false)"));

        yield return Change("option-cycle", "IntOption F(int n){return G(n);}IntOption G(int n){return " +
            Gap + "Optional(n>0,n+1);}" + main + "F(n).value;}",
            [Value(0, -1), Value(0, 0), Value(2, 1), Overflow(Max)],
            ("mutual", "MS5110", "G(n);}IntOption G(int n){return " + Gap + "Optional(n>0,n+1)",
                "^G(n);}IntOption G(int n){return " + Gap + "#F(n)"));

        yield return Change("option-tag", main + "Optional(n,n).hasValue;}",
            [Value(1, Min), Value(0, 0), Value(1, 3)],
            ("method", "GV2011", "Optional(n,n).hasValue", "^Optional(n,n).#hasValue()"),
            ("field", "MS5100", "hasValue", Gap + "#ok"));

        yield return Change("option-text-length", main + "Length(Optional(n!=0,\"🚲e\u0301\").value);}",
            [Value(0, 0), Value(4, -1), Value(4, 1)],
            ("type", "MS5108", "Length(Optional(n!=0,\"🚲e\u0301\")", "^Length(#Optional(n!=0,n)"),
            ("nested", "MS5108", "\"🚲e\u0301\"", "#Optional(n,n)"));

        yield return Change("option-text-position", main + "CodePointAt(Optional(n>=0,\"A🚲e\u0301\").value,n);}",
            [Value(65, 0), Value(0x1F6B2, 1), Value(101, 2), Value(0x301, 3), Bounds(-1), Bounds(4)],
            ("type", "MS5108", "CodePointAt(Optional(n>=0,\"A🚲e\u0301\")", "^CodePointAt(#Optional(n>=0,n)"),
            ("mixed", "MS5108", "CodePointAt(Optional(n>=0,\"A🚲e\u0301\")", "^CodePointAt(" + Gap + "#Optional(n>=0,n)"),
            ("escape", "MS5108", "\"A🚲e\u0301\"", "#\"A🚲e\u0301\\uDFFF\""));

        yield return Change("option-guard", main + "Optional(n>=0,Require(n>0,n+1)).value;}",
            [Value(0, -1), Contract(0), Value(2, 1), Value(Max, Max-1), Overflow(Max)],
            ("member", "MS5100", ".value", "." + Gap + "#error"),
            ("test", "MS5108", "n>0", "#\"🚲\""),
            ("nested", "MS5108", "Require(n>0,n+1)", "#Require(n>0,^Attempt(n))"));

        // The same payload would divide by zero at 1 or overflow at Min.
        // An absence handler or a success handler that ignores it can skip it.
        yield return Change("option-resolve", "int Use(int v){return v+1;}int Absent(){return -1;}" +
            main + "Resolve(Optional(n!=0,1/(n-1)),Use,Absent);}",
            [Value(-1, 0), Division(1), Value(2, 2), Overflow(Min)],
            ("handler", "GV2013", "Resolve(Optional(n!=0,1/(n-1)),Use,Absent)",
                "#Resolve(Optional(n!=0,1/(n-1)),Use,Absent())"));
        yield return Change("option-skip", "IntOption Echo(IntOption x){return x;}" +
            "int Ignore(int v){return 10;}int Absent(){return 20;}" +
            main + "Resolve(Echo(Optional(n!=0,1/(n-1))),Ignore,Absent);}",
            [Value(20, 0), Value(10, 1), Value(10, 2), Value(10, Min)],
            ("type", "MS3058", "IntOption x){return x;", "BoolOption x){return #x;"));

        yield return Change("option-char", "CharOption CH(int i){return Optional(i>=0,(char)i);}" +
            main + "(int)CH(n).value;}",
            [Value(0, -1), Value(0, 0), Value(0xD7FF, 0xD7FF), InvalidValue(0xD800), InvalidValue(0xDFFF),
                Value(0xE000, 0xE000), Value(0x1F6B2, 0x1F6B2), Value(0x10FFFF, 0x10FFFF), InvalidValue(0x110000)],
            ("field", "MS5100", ".value", "." + Gap + "#no"),
            ("cast", "MS5109", "(int)CH(n)", "#CH(n)"));

        yield return Change("option-recursion", "int F(int n,int s){if(n<=0){return s;}" +
            "return F(n-1,s+Optional(n>1,30/(n-1)).value);}" + main + "F(n,0);}",
            [Value(0, 0), Value(0, 1), Value(30, 2), Value(45, 3), Value(73, 7), Value(111, 31)],
            ("direction", "MS5110", "F(n-1,s+", "#F(n+1,s+"),
            ("field", "MS5110", "F(n-1,s+Optional(n>1,30/(n-1)).value", "#F(n-1,s+Optional(n>1,30/(n-1)).^error"),
            ("type", "MS5110", "F(n-1,s+Optional(n>1,30/(n-1))", "#F(n-1,^s+Optional(n>1,false)"));

        // A complete capture exposes the first fault in declaration order.
        // Reading any field of a failed record result raises Contract.
        yield return Change("option-capture", bundle + main + capture + ".error;}",
            [Value(0, 1), Value(4, -1), Value(2, 0), Value(3, 32), Value(5, 0xD800), Value(1, Max)],
            ("type", "MS5108", "(int)Optional", "#Optional"),
            ("test", "MS5108", "n>=0", "#\"🚲\""));
        yield return Change("option-capture-field", bundle + main + capture + ".value.a.v;}",
            [Value(2, 1), Contract(-1), Contract(0), Contract(32), Contract(0xD800), Contract(Max)],
            ("member", "MS5100", ".a.v", ".a." + Gap + "#bad"),
            ("argument", "MS5108", "1/n", "#true"));

        // Project before capture. A fault in a sibling field stays dormant.
        const string build = "Bundle(Box(22/n,1/(n-1)),Box(n+1,1<<n))";
        yield return Change("option-nested", bundle + main + "Optional(n!=0," + build + ".a.v).value;}",
            [Value(0, 0), Value(22, 1), Value(-7, -3), Value(0, 32), Value(0, Max)],
            ("member", "MS5108", build + ".a.v", "#" + build + ".a." + Gap + "^z"),
            ("record", "MS5108", build + ".a.v", "#" + build + ".a"));

        yield return Change("option-fallback", main + "Recover(Optional(n>=0,Require(n!=0,1<<n)).value,2/n);}",
            [Value(0, -1), Division(0), Value(2, 1), Value(Min, 31), Value(0, 32)],
            ("guard", "MS5108", "n!=0", "#\"🚲\""));
        yield return Change("option-saved", "public int main(int n){var x=Optional(n>0,(int)(char)n);" +
            "return Recover(x.value,7)+x.value;}",
            [Value(0, -1), Value(2, 1), InvalidValue(0xD800), Value(0x3ED64, 0x1F6B2), InvalidValue(0x110000)],
            ("field", "MS5100", "+x.value", "+x." + Gap + "#type"));

        yield return Change("attempt-text", main + "Length(Attempt(Require(n>0,\"🚲e\u0301\")).value);}",
            [Value(0, 0), Value(4, 1)],
            ("type", "MS5108", "Length(Attempt(Require(n>0,\"🚲e\u0301\"))", "^Length(#Attempt(Require(n>0,n))"),
            ("method", "GV2011", "Attempt(Require(n>0,\"🚲e\u0301\")).value",
                "^Attempt(Require(n>0,\"🚲e\u0301\")).#value()"));
    }
}
