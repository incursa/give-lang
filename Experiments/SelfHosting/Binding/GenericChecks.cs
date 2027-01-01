// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Compiler;

namespace SelfHosting.Binding;

internal static partial class BinderChecks
{
    static void StackApplications()
    {
        SourceText[] sources = [Load(Stack), Load(Positions), Load(Fixture + "StackChecks.gv")];
        var inputs = ParseProject(sources);
        var result = binder.RunPrepared(inputs);
        EnsureClean(sources, result);
        var package = GivePackage.BindEditableLibraries([.. sources]);
        CompareDeclarations(package, sources, inputs, result);
        var (checkedCalls, _) = CheckPackageCalls(package, sources, result);
        Equal(0, result.UnsupportedBodies.Count(id => id.File == 0), "stack implementation coverage");
        var probe = result.Symbols.Single(s => s.Owner == "FrameChecks" && s.Name == "Probe");
        Equal(false, result.UnsupportedBodies.Contains(probe.Id), "stack caller coverage");
        var uses = result.Calls.Where(c => c.Source == probe.Id && At(result, c.Target).Owner == "Give.Stacks").ToArray();
        Equal(true, uses.Length > 0 && checkedCalls >= uses.Length, "closed stack calls");
        foreach (var use in uses)
        {
            var slot = use.Substitutions.Single();
            Equal(("FrameChecks", "Frame"), (slot.Owner, slot.Name), "imported template argument identity");
            if (use.Result.Name == "Stack")
            {
                Equal("Give.Stacks", use.Result.Owner, "stack owner");
                Equal(slot, use.Result.Arguments.Single(), "preserved stack element");
            }
            if (use.Result.Name == "Frame") Equal("FrameChecks", use.Result.Owner, "projected record owner");
        }
        CompareStages(inputs, result);
        Console.WriteLine($"PASS stack applications | {uses.Length} calls retain the caller's nominal type");
    }

    static void RecordKeys()
    {
        const string plain = "namespace App; public int main(int n){return n;} ";
        const string compare = "namespace App; public bool main(int n){return ";
        const string convert = "namespace App; public int main(int n){return ";
        const string equality = " record Key{int item; equality(item);}";
        const string ordinal = " record Key{int item; ordinal(item); equality(item);}";
        Case("key equality", "", compare + "Key(n)==Key(0);}" + equality, checkedRun: true);
        Case("key inequality", "", compare + "Key(n)!=Key(0);}" + ordinal);
        Case("key conversion", "", convert + "(int)Key(n);}" + ordinal);
        Case("text key", "", compare + "Key(\"a\")==Key(\"b\");} record Key{string k; equality(k);}");
        Case("imported ordinal", "", "namespace App; import Lib; public int main(int n){return (int)Key(n);}",
            "namespace Lib; public" + ordinal);
        Case("wrong key field", "GV2131", plain + "record Key{int k; equality(other);}");
        Case("several key fields", "GV2131", plain + "record Key{int k; int n; equality(k);}");
        Case("array key", "GV2131", plain + "record Key{int[] k; equality(k);}");
        Case("byte buffer key", "GV2131", plain + "record Key{bytes k; equality(k);}");
        Case("private concrete field", "GV4013", plain + "record Key{private int k; equality(k);}");
        Case("generic key", "GV2131", plain + "record Key<T>{T k; equality(k);}");
        Case("repeated equality", "GV2131", plain + "record Key{int k; equality(k); equality(k);}");
        Case("repeated ordinal", "GV2132", plain + "record Key{int k; equality(k); ordinal(k); ordinal(k);}");
        Case("missing equality", "GV2132", plain + "record Key{int k; ordinal(k);}");
        Case("different key names", "GV2132", plain + "record Key{int k; equality(k); ordinal(other);}");
        Case("wide ordinal", "GV2132", plain + "record Key{long k; equality(k); ordinal(k);}");
        Case("boolean ordinal", "GV2132", plain + "record Key{bool k; equality(k); ordinal(k);}");
        Case("unrelated key types", "MS3058", compare + "Key(n)==Other(n);}" + equality +
            " record Other{int item; equality(item);}");
        Case("scalar right of key", "MS3058", compare + "Key(n)==n;}" + equality);
        Case("scalar left of key", "MS3058", compare + "n==Key(n);}" + equality);
        Case("record without equality", "MS5108", compare + "Key(n)==Key(n);} record Key{int k;}");
        Case("record without ordinal", "GV2071", convert + "(int)Key(n);}" + equality);
        Case("ordinal only converts to int", "GV2071", convert + "(int)(long)Key(n);}" + ordinal);
    }

    static void GenericControls()
    {
        RecordKeys();
        Check("stack applications", StackApplications);
        const string main = "namespace App; public int main(int n){return ";
        const string id = " T Id<T>(T x){return x;}";
        const string first = " T First<T>(T x,T y){return x;}";
        const string pair = " record Pair<K,V>{K key; V value;}";
        const string cell = " record Cell<T>{T item;}";
        const string read = " V Read<K,V>(Pair<K,V> p){return p.value;}";
        const string choose = " T Choose<T,U>(U flag,T value){return value;}";
        const string element = " T Element<T>(T[] values){return values[0];}";
        Case("inferred parameter order", "", main + "Choose(true,n);}" + choose, expectedCalls: 1, checkedRun: true);
        Case("explicit pair", "", main + "Choose<int,bool>(true,n);}" + choose, expectedCalls: 1);
        Case("inferred repeat", "", main + "First(n,2);}" + first, expectedCalls: 1);
        Case("explicit text alias", "", "namespace App; public string main(string s){return Id<string>(s);}" + id, expectedCalls: 1);
        Case("inferred text alias", "", "namespace App; public string main(string s){return Id(s);}" + id, expectedCalls: 1);
        Case("inferred array element", "", main + "Element(Append(int[](),n));}" + element, expectedCalls: 1);
        Case("pair projection", "", main + "Pair<bool,int>(true,n).value;}" + pair);
        Case("pair inference", "", main + "Read(Pair<bool,int>(true,n));}" + pair + read, expectedCalls: 1);
        Case("explicit record argument", "", main + "Read<bool,int>(Pair<bool,int>(true,n));}" + pair + read, expectedCalls: 1);
        Case("nominal argument", "", main + "Read(Pair<bool,Box>(true,Box(n))).item;}" +
            pair + read + " record Box{int item;}", expectedCalls: 1);
        Case("typed constructed local", "", "namespace App; public int main(int n){Cell<int> c=Cell<int>(n);return c.item;}" + cell);
        Case("constructed result", "", main + "Pack(n).item;}" + cell +
            " Cell<T> Pack<T>(T value){return Cell<T>(value);}", expectedCalls: 1);
        Case("constructed formal", "", main + "Extract(Cell<int>(n));}" + cell +
            " int Extract(Cell<int> c){return c.item;}", expectedCalls: 1);
        Case("owner can read private field", "", main + "Secret<int>(n).value;} record Secret<T>{private T value;}");
        Case("missing generic evidence", "GV2084", main + "Id();}" + id);
        Case("conflicting scalar evidence", "GV2084", main + "First(n,true);}" + first);
        Case("different array rank", "GV2084", main + "Element(n);}" + element);
        Case("missing constructor type", "GV2084", main + "Cell(n).item;}" + cell);
        Case("explicit argument arity", "GV2084", main + "Choose<int>(true,n);}" + choose);
        Case("too many type arguments", "GV2084", main + "Id<int,bool>(n);}" + id);
        Case("unknown explicit argument", "GV2084", main + "Id<Absent>(n);}" + id);
        Case("unknown second argument", "GV2084", main + "Choose<int,Absent>(true,n);}" + choose);
        Case("explicit input arity", "MS5107", main + "Id<int>();}" + id);
        Case("explicit input mismatch", "MS5108", main + "Id<int>(true);}" + id);
        Case("constructed field mismatch", "MS5108", main + "Cell<int>(true).item;}" + cell);
        Case("constructed arity", "MS5107", main + "Cell<int>().item;}" + cell);
        Case("open return mismatch", "GV2082", main + "Id(n);} T Id<T>(T x){return 9;}");
        Case("implicit open forwarding", "GV2082", main + "Id(n);} T Id<T>(T x){return Next(x);} T Next<T>(T x){return x;}");
    }
}
