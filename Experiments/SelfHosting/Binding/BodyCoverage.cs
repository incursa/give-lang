// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace SelfHosting.Binding;

internal static partial class BinderChecks
{
    static void ScalarBodyChecks()
    {
        const string entry = "namespace App; public ";
        const string integer = entry + "int main(int n){return ";
        const string boolean = entry + "bool main(int n){return ";
        const string text = entry + "string main(int n){return ";
        const string bytes = entry + "bytes main(int n){return ";
        Case("character range", "", entry + "bool main(char c){return c>='a' && c<='z';}");
        Case("bit order", "", boolean + "(bit)0<(bit)1;}");
        Case("character compared with int", "MS5108", boolean + "'a'<n;}");
        Case("int compared with character", "MS5108", boolean + "n>='a';}");
        Case("character equality with int", "MS5108", boolean + "'a'==n;}");
        Case("unsigned literal and operations", "", entry +
            "ulong main(ulong n){return (18446744073709551615UL-n)/2UL;}", checkedRun: true);
        Case("mixed signed words", "", entry + "long main(uint n,int x){return n+x;}");
        Case("narrow literal promotion", "", entry + "byte main(byte n){return n+1;}");
        Case("no common width", "MS5108", entry + "ulong main(ulong n,int x){return n+x;}");
        Case("negative byte cast", "GV2072", integer + "(byte)-1;}");
        Case("out of range bit", "GV2072", integer + "(int)(bit)2;}");
        Case("surrogate cast", "GV2072", integer + "(int)(char)55296;}");
        Case("last Unicode scalar", "", integer + "(int)(char)1114111;}");
        Case("constant narrow return", "", entry + "byte main(){return 255;}");
        Case("constant narrow overflow", "MS5109", entry + "byte main(){return 256;}");
        Case("constant narrow argument", "", integer + "W(255);} int W(byte b){return (int)b;}", expectedCalls: 1);
        Case("narrow argument overflow", "MS5108", integer + "W(256);} int W(byte b){return (int)b;}");
        Case("format fitting unsigned literal", "", text + "FormatInt(1UL);}");
        Case("format unsigned overflow", "MS5108", text + "FormatInt(18446744073709551615UL);}");
        Case("format unsigned parameter", "MS5108", entry + "string main(uint n){return FormatInt(n);}");
        Case("format character", "MS5108", text + "FormatInt('x');}");
        Case("format arity", "MS5107", text + "FormatInt(1,2);}");
        Case("parsed text", "", integer + "ParseInt(Trim(FormatInt(n)));}");
        Case("parse source", "MS5108", integer + "ParseInt(n);}");
        Case("trim source", "MS5108", text + "Trim(n);}");
        Case("hex bytes", "", bytes + "Unhex(\"475601\");}");
        Case("hex failure stays at runtime", "", bytes + "Unhex(\"ZZ\");}");
        Case("hex source", "MS5108", bytes + "Unhex(n);}");
        Case("hex arity", "MS5107", bytes + "Unhex();}");
        Case("guarded constant", "", integer + "Require(1L,n);}");
        Case("guarded array", "", integer + "Count(Require(true,int[]()));}");
        Case("guarded record", "", integer + "Require(n,Key(n)).x;} record Key{int x;}", checkedRun: true);
        Case("guarded scalar", "", integer + "Require(n>0,1/n);}");
        Case("guard arity", "MS5107", integer + "Require(n);}");
        Case("guard predicate", "MS5108", integer + "Require(\"x\",n);}");
        Case("guard wide predicate", "MS5108", entry + "int main(long n){return Require(n,1);}");
        Case("guard wide constant", "MS5108", integer + "Require(2147483648L,n);}");
        Case("guarded option", "MS5108", integer + "Require(true,Optional(n,n)).value;}");
        Case("recover record", "", integer + "Recover(Key(n),Key(1)).x;} record Key{int x;}");
        Case("recover promoted", "", entry + "long main(int n){return Recover(n,1L);}");
        Case("recover different values", "MS5108", integer + "Recover(n,true);}");
        Case("recover arity", "MS5107", integer + "Recover(n);}");
        Case("recover needs owned payload", "MS5108", integer + "Recover(Optional(n,n),Optional(n,n)).value;}");
    }

    static void BranchAndContractChecks()
    {
        const string entry = "namespace App; public int main(int n)";
        Case("chained branches", "", entry + "{if(n<0){return -n;}else if(n==0){return 0;}else{return 1;}}", checkedRun: true);
        Case("chained fallthrough", "", entry +
            "{var x=n;if(n<0){x=-n;}else if(n==0){return 2;}else{return 1;}return x;}");
        Case("chained local scopes", "", entry +
            "{if(n<0){var x=-n;return x;}else if(n>0){var x=n;return x;}else if(n==0){return 3;}return 0;}");
        Case("chained loop exits", "", entry +
            "{var x=0;for(var i=0;i<n;i++){if(i==0){continue;}else if(i>2){break;}x=i;}return x;}");
        Case("else if guard", "MS5108", entry + "{if(n<0){return 0;}else if(\"a\"){return 1;}return 2;}");
        Case("else if local scope", "MS5105", entry +
            "{if(n<0){var x=n;return x;}else if(x==0){return 1;}return 2;}");
        Case("both contract clauses", "", entry + " requires(n>0 && n<100) ensures(result==n){var x=n;return x;}",
            checkedRun: true);
        Case("parameter condition", "", entry + " requires(n){return n;}");
        Case("postcondition only", "", entry + " ensures(result>0){if(n<=0){return 1;}else{return n;}}");
        Case("contract helper", "", entry + " requires(Valid(n)) ensures(Valid(result)){return n;}" +
            " bool Valid(int input){return input>=0;}", expectedCalls: 2);
        Case("invalid contract test", "MS5108", entry + " requires(\"bad\"){return n;}");
        Case("invalid postcondition test", "MS5108", entry + " ensures('x'){return n;}");
        Case("contract name", "MS5105", entry + " requires(m>0){return n;}");
        Case("contract helper missing", "MS5106", entry + " requires(Missing(n)){return n;}");
        Case("result before body", "MS5105", entry + " requires(result>0){return n;}");
        Case("local outside contract", "MS5105", entry + " ensures(x>0){var x=n;return x;}");
        Case("result parameter collision", "GV2011", "namespace App; public int main(int result) ensures(result>0){return result;}");
        Case("duplicate contract", "MS2001", entry + " requires(n>0) requires(true){return n;}");
        Case("reversed contracts", "MS2001", entry + " ensures(result>0) requires(n>0){return n;}");
    }
}
