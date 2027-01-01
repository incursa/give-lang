// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

internal sealed record Example(string Name, string Body, string? Code = null, int Start = -1, int Width = 0, int? Result = null)
{
    internal const string Header = "namespace Sample;\r\n";
    internal const string Helper = "int Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}";

    internal string Prefix { get; init; } = Header;
    internal SourceText Source => new(Prefix + Body, "Sample.gv");

    // Expectations are authored independently of both compilers. Offsets include the prefix.
    private static readonly Example[] General =
    [
        new("reserved helper", Helper, "MS5103", 23, 3),
        new("original corpus", Helper, "MS5103", 22, 3) { Prefix = "namespace Trial;\r\n" },
        new("single line", Helper, "MS5103", 22, 3) { Prefix = "namespace Sample; " },
        new("case-sensitive helper", "int sum(int a,int b){return a+b;} public int main(){return sum(7,3);}", Result: 10),
        new("longer identifier", "int Sum1(int a,int b){return a+b;} public int main(){return Sum1(8,1);}", Result: 9),
        new("unused helper", "int Sum(int x){return x;} public int main(){return 7;}", "MS5103", 23, 3),
        new("public helper", "public int Sum(int x){return x;} public int main(){return 7;}", "MS5103", 30, 3),
        new("other operation", "int Widen(int n){return n;} public int main(){return Widen(7);}", "MS5103", 23, 5),
        new("parameter", "public int main(int Sum){return Sum;}", "MS5104", 39, 3),
        new("unused parameter", "int F(int Sum){return Sum;} public int main(){return 0;}", "MS5104", 29, 3),
        new("local", "public int main(){var Sum=3;return Sum;}", "MS5104", 41, 3),
        new("record", "record Sum { int x; } public int main(){return Sum(7).x;}", "GV2004", 26, 3),
        new("field", "record T { int Sum; } public int main(){return T(7).Sum;}", Result: 7),
        new("builtin arity", "public int main(){return Sum(1,2);}", "MS5107", 44, 3),
        new("trivia", "\t/*\U0001F3B8*/int Sum(int a){return a;}public int main(){return 3;}", "MS5103", 30, 3),
        new("mixed breaks", "// abc \U0001f3b8\r    int Sum(int n){return n;} public int main(){return Sum(7);}", "MS5103", 37, 3),
        new("duplicate", "int F(){return 1;} int F(){return 2;} public int main(){return F();}", "MS5103", 42, 1),
        new("unbound name", "public int main(){return missing;}", "MS5105", 44, 7),
        new("unexpected scalar", "public int main(){return \U0001F3B8;}", "MS1001", 44, 2),
        new("open comment", "public int main(){return 1;} /*unclosed", "MS1002", 48, 2),
        new("missing argument", "public int main(){return F(1,,2);} int F(int x,int y){return x+y;}", "MS2005", 48),
        new("missing expression", "public int main(){var broken=; return missing;}", "MS2004", 48),
        new("end of file", "public int main(){return 1;", "MS2001", 46),
        new("final break", "public int main(){return 1;\r\n", "MS2001", 48),
        new("empty", "", "MS2002", 0) { Prefix = "" }
    ];

    private static readonly Example[] Expressions =
    [
        new("return type", "public int main(){return true;}", "MS5109", 44, 4),
        new("grouped return with trivia", "public int main(){return ( /*x*/ true );}", "MS5109", 44, 14),
        new("comment before return value", "public int main(){return /*a*/ true;}", "MS5109", 50, 4),
        new("character result", "public int main(){return 'a';}", "MS5109", 44, 3),
        new("comparison result", "public int main(){return 1 == 2;}", "MS5109", 44, 6),
        new("positive overflow", "public int main(){return 2147483648;}", "MS5109", 44, 10),
        new("negative overflow", "public int main(){return -2147483649;}", "MS5109", 44, 11),
        new("builtin argument", "public int main(){return Length(1);}", "MS5108", 51, 1),
        new("builtin arity before argument", "public int main(){return Length(1,2);}", "MS5107", 44, 6),
        new("first builtin argument", "public int main(){return CodePointAt(3,1);}", "MS5108", 56, 1),
        new("second builtin argument", "public int main(){return CodePointAt(\"abc\",false);}", "MS5108", 62, 5),
        new("left operand", "public int main(){return true+1;}", "MS5108", 44, 4),
        new("right operand", "public int main(){return 1+true;}", "MS5108", 46, 4),
        new("grouped operand", "public int main(){return 1 + (true);}", "MS5108", 48, 6),
        new("unary operand", "public int main(){return -true;}", "MS5108", 45, 4),
        new("conditional arm", "public int main(){return if (true) { 1 } else { true };}", "MS5108", 67, 4),
        new("local initializer", "public int main(){int n=true;return n;}", "MS5109", 43, 4),
        new("inferred local use", "public int main(){var n=true;return n;}", "MS5109", 55, 1),
        new("unused helper result", "bool F(){return 7;} public int main(){return 5;}", "MS5109", 35, 1),
        new("user call first argument", "int F(int x,int y){return x+y;} public int main(){return F(true,1);}", "MS5108", 78, 4),
        new("user call second argument", "int F(int x,int y){return x+y;} public int main(){return F(1,false);}", "MS5108", 80, 5),
        new("user arity before argument", "int F(int x,int y){return x+y;} public int main(){return F(true);}", "MS5107", 76, 1),
        new("record argument", "record T { int x; bool ok; } public int main(){return T(3,4).x;}", "MS5108", 77, 1),
        new("record field", "record T { int x; } public int main(){return T(3).y;}", "MS5100", 69, 1),
        new("record result", "record T { int x; } public int main(){return T(3);}", "MS5109", 64, 4),
        new("duplicate parameter", "public int main(int x,int x){return x;}", "MS5104", 45, 1),
        new("text argument", "public int main(){return Length(\"\U0001F3B8\");}", Result: 2),
        new("record control", "record T { int x; bool ok; } public int main(){return T(3,true).x;}", Result: 3)
    ];

    internal static readonly Example CallBeforeDeclaration = new("call before reserved function",
        "public int main(){return Sum(7,3);}\nint Sum(int a,int b){return a+b;}", "MS5107", 44, 3);
    internal static readonly Example ForwardCall = new("forward reference",
        "public int main(){return sum(7,3);}\nint sum(int a,int b){return a+b;}", Result: 10);

    // The earlier body and a later declaration can both produce binding diagnostics.
    internal static readonly Example[] Ordering =
    [
        CallBeforeDeclaration,
        new("missing name before reserved function",
            "public int main(){return missing;}\nint Sum(int a){return a;}", "MS5105", 44, 7),
        new("missing name before reserved parameter",
            "public int main(){return missing;}\nint F(int Sum){return Sum;}", "MS5105", 44, 7),
        new("valid body before reserved function",
            "public int main(){return 1;}\nint Sum(int a){return a;}", "MS5103", 52, 3),
        new("valid call to a helper with a bad parameter",
            "public int main(){return F(7);}\nint F(int Sum){return Sum;}", "MS5104", 61, 3),
        new("valid forward call beyond a rejected helper",
            "public int main(){return G(1);}\nint Sum(int a,int b){return a+b;}\nint G(int x){return x;}", "MS5103", 55, 3),
        new("valid call before a missing name",
            "public int main(){return G(1)+missing;}\nint Sum(int a,int b){return a+b;}\nint G(int x){return x;}",
            "MS5105", 49, 7),
        new("earlier error in an unused body",
            "int Foo(){return missing;} int F(int Sum){return Sum;}public int main(){return 7;}", "MS5105", 36, 7),
        new("missing helper before reserved function",
            "public int main(){return Other(7);}\nint Sum(int a,int b){return a+b;}", "MS5106", 44, 5),
        new("different operation before rejected function",
            "public int main(){return Widen(7,8);}\nint Widen(int a){return a;}", "MS5107", 44, 5),
        new("earlier local conflicts with operation",
            "public int main(){var Sum=3;return Sum;}\nint Sum(int a,int b){return a+b;}", "MS5104", 41, 3),
        new("missing name before duplicate function",
            "public int main(){return missing;}\nint F(int x){return x;}\nint F(int x){return x;}", "MS5105", 44, 7),
        new("missing name before reserved record",
            "public int main(){return missing;}\nrecord Sum { int x; }", "MS5105", 44, 7),
        new("multiple rejected declarations",
            "public int main(){return missing;}\nint Sum(int a,int b){return a+b;}\nint Widen(int a){return a;}\nint F(int Sum){return Sum;}",
            "MS5105", 44, 7),
        new("supplementary trivia before a call",
            "\t/*\U0001F3B8*/public int main(){return Sum(1,2);}\nint Sum(int a,int b){return a+b;}", "MS5107", 51, 3),
        new("record declared after rejected helper",
            "public int main(){return Pair(1).x;}\nint Sum(int a,int b){return a+b;}\nrecord Pair { int x; }", "MS5103", 60, 3),
        new("earlier return mismatch",
            "public int main(){return true;}\nint Sum(int a,int b){return a+b;}", "MS5109", 44, 4),
        new("earlier builtin argument",
            "public int main(){return CodePointAt(1,2);}\nint Sum(int a,int b){return a+b;}", "MS5108", 56, 1),
        new("earlier missing field on a forward record",
            "public int main(){return Pair(1).missing;}\nint Sum(int a,int b){return a+b;}\nrecord Pair { int x; }",
            "MS5100", 52, 7),
        ForwardCall
    ];

    internal static readonly Example[] All = [.. General, .. Expressions, .. Ordering];
}
