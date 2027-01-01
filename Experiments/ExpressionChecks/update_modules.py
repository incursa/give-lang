# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run against Release Library and RequestHost. Check scoped update module boundaries."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from arrays import compile_give, pin
from indexing import LIBRARY, check, source
from primitives import call, rejected

SCHEMA = b"give.module.v17"


def prior(folder):
    # Captured at 65bbb02. Spelling alone never selects update syntax.
    examples = [
        ("Old", "namespace Old;public int mut(int n){return n;}public int void(int n){return mut(n);}",
         "e1c53b9e6c5e013d964cc7f636475f19cbe01d4d0bf97d53721f3fc093e6e2bd"),
        ("Marks", "namespace Marks;public record void{int mut;}public void Make(int mut){return void(mut);}",
         "e01396e6a14546c53834f5d6c3c573cfe01b401e8cd1dec8981914992f8d2c70"),
        ("Legacy", "namespace Legacy;public record Counter{int x;operation int Read(){return self.x;}}"
         "public int Get(Counter c){return c.Read();}",
         "04ef6e461c8cd3b0b17740d4d1325ab938d2729278d243a1a06c4b290ddde696"),
        ("Dormant", "namespace Dormant;private record R{int x;}private int Hidden(int n){"
         "var r=R(1);for(var i=0;i<n;i++){r=R(r.x+i);}return r.x;}public int Total(int n){return n;}",
         "8f49dab6b2295c1b4e9cc0b639f611b75cfdeab59c64b541fb6322e9f69ac390")]
    for name, text, digest in examples:
        data = compile_give("pack", name, source(folder, name, text))
        check(pin(data) == digest and b'"mutParameter"' not in data, name)
        module = folder / "prior.module"
        client = source(folder, "Client", f"namespace Client;import {name};public int main(int x){{return x;}}")
        module.write_bytes(data)
        compile_give("package", "--module", module, digest, client)
        wrong = data.replace(json.loads(data)["schema"].encode(), SCHEMA)
        module.write_bytes(wrong)
        compile_give("package", "--module", module, pin(wrong), client, reject="schema does not match")
    print("PASS prior contextual names, receiver and v16 pins")


def exercise(folder, name, texts, body, answers):
    files = [source(folder, name + str(i), text) for i, text in enumerate(texts)]
    client = source(folder, "App", f"namespace App;import {name};public int main(int n){{{body}}}")
    data = compile_give("pack", name, *files)
    doc = json.loads(data)
    check(doc["schema"] == SCHEMA.decode(), doc)
    if len(files) > 1:
        check(compile_give("pack", name, *reversed(files)) == data, "file order")
    module = folder / (name + ".module")
    module.write_bytes(data)
    digest = pin(data)
    rejected("dotnet", LIBRARY, "project-check", "--legacy-text", "--pack", name, *files)
    compile_give("package", "--legacy-text", "--module", module, digest, client, reject="GV2093")
    compile_give("link", module, digest, client, reject="package")
    compile_give("package", "--module", module, "0" * 64, client, reject="pin")
    package = compile_give("package", "--module", module, digest, client)
    check(package == compile_give("package", "--entry", "App.main", client, *files), name)
    check(json.loads(package)["exports"] == ["App.main"], name)
    target = folder / (name + ".json")
    target.write_bytes(package)
    call(target, [("App.main", [str(n)], str(value), None) for n, value in answers])
    print("PASS", name, digest)
    return data, module, client, files


def altered(folder, client, data, *changes):
    # Re-pin every forgery and take the same successful package admission path.
    module = folder / "altered.module"
    for wrong in changes:
        check(wrong != data, data)
        module.write_bytes(wrong)
        rejected("dotnet", LIBRARY, "package", "--module", module, pin(wrong), client)


def signature(name, result, position, *parameters):
    return dict(name=name, result=result, constant=False, mutParameter=position,
                parameters=[dict(name=k, type=v) for k, v in parameters])


def public(folder):
    text = """namespace CounterOps;
public record Counter {
    int x;
    private operation int Secret(){ return self.x; }
    internal operation int Inside(){ return self.x; }
    mut operation void Bump(int n){ self=Counter(self.x+n); }
    operation void CopyTo(mut Counter dst){ dst=Counter(self.x); }
    operation int Read(){ return self.x; }
}
public void Add(mut Counter c,int n){ c=Counter(c.x+n); }
public void AddTo(int n,mut Counter c){ Add(mut c,n); }
public void Double(mut int x,int previous){ x=x+previous; }
"""
    body = """var c=Counter(n);
var old=c;
AddTo(2,mut c);
mut c.Bump(3);
var dst=Counter(0);
c.CopyTo(mut dst);
var x=dst.Read();
Double(mut x,x);
return x+old.x;"""
    data, module, client, files = exercise(folder, "CounterOps", [text], body, [(-5, -5), (0, 10), (4, 22)])
    doc = json.loads(data)
    c, n, receiver = ("c", "Counter"), ("n", "int"), ("self", "Counter")
    check(doc["exports"] == [signature("Add", "void", 0, c, n), signature("AddTo", "void", 1, n, c),
                             signature("Double", "void", 0, ("x", "int"), ("previous", "int"))], doc)
    check(doc["types"][0]["members"] == [signature("Bump", "void", 0, receiver, n),
                                         signature("CopyTo", "void", 1, receiver, ("dst", "Counter")),
                                         signature("Read", "int", None, receiver)], doc)
    # A primitive mutator remains callable through source, never a service route.
    auto = compile_give("package", client, *files)
    check(json.loads(auto)["exports"] == ["App.main"], auto[:256])
    rejected("dotnet", LIBRARY, "package", "--entry", "CounterOps.Double", client, *files)
    rejected("dotnet", LIBRARY, "package", "--record-entry", "CounterOps.Add", client, *files)
    for code in ("Double(mut n,n);return n;", "var x=n;Double(x,n);return x;",
                 "var c=Counter(n);c.Bump(3);return c.x;", "var c=Counter(n);return c.Secret();",
                 "var c=Counter(n);return c.Inside();"):
        bad = source(folder, "Bad", "namespace Bad;import CounterOps;public int main(int n){" + code + "}")
        rejected("dotnet", LIBRARY, "package", "--module", module, pin(data), bad)
    altered(folder, client, data, data + b" ",
            data.replace(b'"result":"void"', b'"result":"Counter"', 1),
            data.replace(b'"mutParameter":1', b'"mutParameter":0', 1),
            data.replace(b',"mutParameter":null', b'', 1),
            data.replace(b'"mutParameter":0', b'"mutParameter":null'),
            data.replace(b'"mutParameter":0', b'"mutParameter":0,"mutParameter":0', 1),
            data.replace(b'"mutParameter":1', b'"mutParameter":2'),
            *(data.replace(SCHEMA, f"give.module.v{v}".encode()) for v in (1, 4, 11, 12, 13, 14, 15, 16)))


def receivers(folder):
    # No function declaration or call at the top level selects this schema.
    data, _, _, _ = exercise(folder, "Only", [
        "namespace Only;public record Meter{int x;mut operation void Bump(int n){self=Meter(self.x+n);}}"
    ], "var a=Meter(n);var b=a;mut b.Bump(4);return a.x+b.x;", [(3, 10)])
    check(pin(data) == "64084bf9353645ac455a70e2c376ec8ac51add69d03136f0433b848f518927bd", data)
    # A normal result named void and the update marker have distinct metadata.
    literal, _, _, _ = exercise(folder, "Literal", [
        "namespace Literal;public record void{int mut;}public void Make(int mut){return void(mut);}"
        "public void Change(mut int n){n=n+1;}"
    ], "var a=n;Change(mut a);var b=Make(a);return b.mut;", [(3, 4)])
    check(json.loads(literal)["exports"] == [signature("Make", "void", None, ("mut", "int")),
                                             signature("Change", "void", 0, ("n", "int"))], literal)
    seed, module, _, _ = exercise(folder, "Seed", [
        "namespace Seed;public const int Start=12;public void Add(mut int x,int n){x=x+n;}"
    ], "var x=Start;Add(mut x,n);return x+Start;", [(3, 27)])
    bad = source(folder, "Bad", "namespace Bad;import Seed;public int main(int n){Add(mut Start,n);return Start;}")
    rejected("dotnet", LIBRARY, "package", "--module", module, pin(seed), bad)


def local(folder):
    data, module, client, _ = exercise(folder, "Local", [
        "namespace Local;private void Plus(mut int x,int n){x=x+n;}",
        "namespace Local;public int Next(int n){var x=n;Plus(mut x,1);return x;}"
    ], "return Next(n);", [(0, 1), (5, 6)])
    check(json.loads(data)["exports"] == [signature("Next", "int", None, ("n", "int"))], data)
    hidden = source(folder, "Hidden", "namespace Hidden;import Local;public int main(int n){"
                    "var x=n;Plus(mut x,1);return x;}")
    rejected("dotnet", LIBRARY, "package", "--module", module, pin(data), hidden)
    marked, _, _, _ = exercise(folder, "Context", [
        "namespace Context;private record void{int mut;}public void Change(mut int n){n=n+1;}"
    ], "var x=n;Change(mut x);return x;", [(3, 4)])
    check(json.loads(marked)["exports"] == [signature("Change", "void", 0, ("n", "int"))], marked)
    # Removing the nullable field as well as the tag would otherwise imitate v4.
    altered(folder, client, data, data.replace(SCHEMA, b"give.module.v4").replace(b',"mutParameter":null', b''))
    unused, sealed, user, _ = exercise(folder, "Unused", [
        "namespace Unused;private int Make(int n){return n+1;}private const int Seed=Make(0);"
        "private void Idle(mut int x){}public int Id(int n){return n+Seed;}"
    ], "return Id(n);", [(7, 8)])
    # Correctly tagged sources re-evaluate initializers under the caller's
    # quota. A false earlier label must fail before spending that quota.
    compile_give("package", "--const-slots", "0", "--module", sealed, pin(unused), user, reject="GV2080")
    wrong = unused.replace(SCHEMA, b"give.module.v16").replace(b',"mutParameter":null', b'')
    sealed.write_bytes(wrong)
    compile_give("package", "--const-slots", "0", "--module", sealed, pin(wrong), user, reject="schema does not match")
    # Replacing only the checked body leaves the signature identical.
    altered(folder, user, unused, unused.replace(b"Idle(mut int x){}", b"Idle(mut int x){x=true;}"))
    mixed, _, consumer, _ = exercise(folder, "Mixed", [
        "namespace Mixed;private record R{int x;}private void Push(mut int[] a,int n){a=Append(a,n);}"
        "public int CountUp(int n){var r=R(1);var a=int[]();for(var i=0;i<n;i++){"
        "Push(mut a,r.x);r=R(r.x+i);}return Count(a)+r.x;}"
    ], "return CountUp(n);", [(0, 1), (4, 11)])
    altered(folder, consumer, mixed, *(mixed.replace(SCHEMA, f"give.module.v{v}".encode())
            .replace(b',"mutParameter":null', b'') for v in (14, 16)))


def laws(folder):
    # The proof label covers the combined source. Its public update signatures
    # retain the exact writable slot even when the argument types coincide.
    prefix = ("namespace Steps; public void Shift(int by,mut int x){x=x+by;}"
              "public theorem PlusZero(int n) proves n+0 == n {")
    client = source(folder, "Read", "namespace Read;import Steps;"
                    "public theorem ClientLaw(int x) proves x+0==x {by Use(PlusZero,x);}"
                    "public int main(int n){var k=n;Shift(4,mut k);return k;}")
    versions = []
    for by, schema in (("by AddZero(n);", "give.module.v18"), ("", "give.module.v19")):
        src = source(folder, "Steps", prefix + by + "rewrite forward;}")
        data = compile_give("pack", "Steps", src)
        parsed = json.loads(data)
        check(parsed["schema"] == schema, parsed)
        check(parsed["exports"] == [signature("Shift", "void", 1, ("by", "int"), ("x", "int"))], parsed)
        check([t["name"] for t in parsed["theorems"]] == ["PlusZero"], parsed)
        sealed = folder / "Steps.module"
        sealed.write_bytes(data)
        package = compile_give("package", "--module", sealed, pin(data), client)
        check(package == compile_give("package", src, client), "mixed module source changed")
        check(b"PlusZero" not in package and b"ClientLaw" not in package, "proof retained")
        plan = folder / "read.json"
        plan.write_bytes(package)
        call(plan, [("Read.main", ["0"], "4", None), ("Read.main", ["-4"], "0", None)])
        altered(folder, client, data, data.replace(b'"mutParameter":1', b'"mutParameter":0'),
                data.replace(schema.encode(), SCHEMA))
        versions.append((pin(data), package, parsed["proofs"]))
    check(versions[0][0] != versions[1][0] and versions[0][1:] == versions[1][1:],
          "Explicit and inferred declarations must have separate source pins and equivalent evidence")
    compile_give("package", "--module", sealed, versions[0][0], client, reject="pin")
    stale = source(folder, "LegacyBroken", "namespace Steps;public void Shift(mut int x){x=x+1;}"
                   "private const int Fault=1/0;")
    compile_give("project-check", "--legacy-text", "--pack", "Steps", stale, reject="GV2093")
    print("PASS v18 and v19 with updates, separate pins and identical evidence and execution")


def barriers(folder):
    for name, text in [
        ("Flat", "void Set(mut int x){x=1;}"),
        ("Open", "namespace Open;public void Set<T>(mut T x,T y){x=y;}"),
        ("Hidden", "namespace Hidden;private record R{int x;}public void Set(mut R r){r=R(0);}"),
        ("Raw", "namespace Raw;public void Set(mut int[] a){a=int[]();}"),
        ("LongName", "namespace LongName;public void " + "M" * 201 + "(mut int n){n=0;}"),
        ("Bad", "namespace Bad;private void Wrong(mut int x){x=true;}public int Keep(int n){return n;}")]:
        rejected("dotnet", LIBRARY, "pack", name, source(folder, name, text))
    for name, prefix in (("Flat", ""), ("Scoped", "namespace Scoped;public ")):
        data = compile_give("pack", name, source(folder, name, prefix + "int Keep(int n){return n;}"))
        module = folder / "old.module"
        module.write_bytes(data)
        client = source(folder, "Consumer", ("" if not prefix else "namespace Consumer;import Scoped;private ") +
                        "void Change(mut int x){x=Keep(2);}" + ("public " if prefix else "") +
                        "int main(int x){var y=x;Change(mut y);return y;}")
        compile_give("link", module, pin(data), client, reject="package")
    print("PASS flat, open, visibility, dormant error, array and scalar link barriers")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        root = Path(directory)
        prior(root)
        public(root)
        receivers(root)
        local(root)
        laws(root)
        barriers(root)
