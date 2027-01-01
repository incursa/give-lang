// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace SelfHosting.Binding;

internal static partial class BinderChecks
{
    static void ProductControls()
    {
        const string open = "namespace App; public int Run(int x){return ";
        const string handlers = " int Got(int n){return n;} int Missing(){return -1;}";
        const string resolved = "Resolve(Optional(x,7),Got,Missing)";
        Case("optional fields", "", "namespace App; public int Run(int x){var v=Optional(x,42);return v.hasValue+v.value;}");
        Case("optional helper", "", open + "Wrap(x).value;} private IntOption Wrap(int n){return Optional(n,n);}", expectedCalls: 1);
        Case("optional parameter", "", open + "Read(Optional(true,x));} int Read(IntOption v){return v.value;}", expectedCalls: 1);
        Case("resolve optional", "", open + resolved + ";}" + handlers, checkedRun: true);
        Case("resolve result", "", open + "Resolve(Attempt(10/x),Got,Failed);} int Got(int n){return n;} int Failed(int code){return -code;}");
        Case("attempt fields", "", "namespace App; public int Run(int x){var r=Attempt(12/x);return r.ok+r.error+r.value;}");
        Case("public option", "GV4011", "namespace App; public IntOption Wrap(int x){return Optional(true,x);}");
        Case("internal option", "GV4011", "namespace App; internal IntOption Wrap(int x){return Optional(true,x);}");
        Case("option arity", "MS5107", open + "Optional(x).value;}");
        Case("option receiver", "MS5100", open + "Optional(x,1).ok;}");
        Case("option payload", "MS5108", open + "Optional(x,Box(2)).value;} record Box{int n;}");
        Case("option guard", "MS5108", open + "Optional(\"bad\",x).value;}");
        Case("unresolved handlers", "GV2013", open + resolved + ";}");
        Case("handler input", "GV2013", open + resolved + ";} int Got(bool n){return 1;} int Missing(){return -1;}");
        Case("handler return", "GV2013", open + resolved + ";} int Got(int n){return n;} bool Missing(){return true;}");
        Case("missing handler arity", "GV2013", open + resolved + ";} int Got(int n){return n;} int Missing(int n){return n;}");
        Case("bad source", "GV2013", open + "Resolve(x,Got,Missing);}" + handlers);
        BodyControl("optional division", "int main(int parts){var portion=Optional(if(0<parts){1}else{0},100/parts);return Resolve(portion,Got,Missing);}" + handlers);
        BodyControl("named option and fields", "int main(int x){IntOption o=Optional(x,3);return o.hasValue+o.value;}");
        BodyControl("nested optional", "int main(int x){return Optional(true,Resolve(Optional(x,x),Got,Missing)).value;}" + handlers);
        BodyControl("optional field error", "int main(){return Optional(true,1).tag;}", "MS5100");
        BodyControl("optional argument count", "int main(){return Optional(1).value;}", "MS5107", "MS5100");
        BodyControl("optional invalid payload", "int main(){return Optional(true,int[]()).value;}", "MS5108", "MS5100");
        Case("wide unsigned guard", "", "namespace App; public int Run(ulong x){return Optional(x,3).value;}");
        Case("narrow guard", "", "namespace App; public int Run(byte x){return Optional(x,3).value;}");
        Case("branch long guard", "", "namespace App; public int Run(long n){return if(n){1}else{0};}");
        Case("bit guard", "MS5108", "namespace App; public int Run(bit x){return Optional(x,3).value;}");
        Case("character guard", "MS5108", "namespace App; public int Run(char x){return Optional(x,3).value;}");
        BodyControl("optional invalid predicate", "int main(){return Optional(1L,7).value;}", "MS5108");
        BodyControl("option constructor", "IntOption main(int x){return IntOption(1,x);}", "GV2004");
        BodyControl("option result mismatch", "int main(){return Optional(true,false).value;}", "MS5109");
        BodyControl("resolve wrong shape", "int main(){return Resolve(Optional(true,1),1,2);}", "GV2013");
        BodyControl("resolve ordinary integer", "int main(){return Resolve(3,Got,Missing);}" + handlers, "GV2013");
        BodyControl("resolve unicode offset", "// 🎸\r\nint main(){return Resolve(Optional(true,1),Got,Missing);}", "GV2013");
        (string Scalar, string Product)[] values =
        [
            ("bit","Bit"), ("bool","Bool"), ("sbyte","SByte"), ("byte","Byte"), ("short","Short"),
            ("ushort","UShort"), ("int","Int"), ("uint","UInt"), ("long","Long"), ("ulong","ULong"),
            ("char","Char"), ("string","Text"), ("bytes","Bytes"), ("lines","Lines")
        ];
        foreach (var (scalar, product) in values)
            BodyControl(product + " option", $"{product}Option main({scalar} x){{return Optional(true,x);}}");
    }
}
