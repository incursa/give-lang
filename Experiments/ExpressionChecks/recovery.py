# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Retained error observation, private result helpers, model and rebuild compatibility."""
import importlib.util
import json
import sys
from base64 import b64encode
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, LIBRARY, PREVIEW, ROOT, TOOL, check, run, source
from primitives import HOST, call, rejected


def direct(folder):
    # Hand-assemble the two definitions. 40 is Unhex, 68 observes the failure
    # code and 70 observes the payload. The operations predate profile 12.
    raw = (b"GML\0\x0c\0\0\0\0\0\x02" +
           b"\rReading.Error" + bytes([1,1,3,0,2,40,4,1,1,68,0,1,2,3,0]) +
           b"\rReading.Value" + bytes([1,1,3,4,2,40,4,1,1,70,4,1,2,3,0]))
    text = HERE.parent / "ModelLanguage/examples/Reading.gasm"
    binary, plan, listing = (folder / ("fromModel." + ext) for ext in ("gmb","json","gasm"))
    for a,b in ((text,binary),(binary,plan),(plan,listing)):
        run("dotnet",TOOL,"recovery",a,b)
    check(binary.read_bytes() == raw and text.read_bytes() == listing.read_bytes(), "independent recovery model")
    check(json.loads(plan.read_bytes())["schema"] == "give.entries.v12", "entry version")
    samples = ["","Aa","01FF","aB01","00"*256,"A","X","Z0","0 ","  ","ab cd","💡","\0","۱۲"]
    rows = []
    for s in samples:
        valid = len(s)%2 == 0 and all(c in "0123456789abcdefABCDEF" for c in s)
        rows += [("Reading.Error",[s],"0" if valid else "5",None),
                 ("Reading.Value",[s],b64encode(bytes.fromhex(s)).decode() if valid else "",None)]
    call(plan,rows)
    bad, out = folder / "bad.gmb", folder / "invalid.json"
    downgrade = raw.replace(b"GML\0\x0c",b"GML\0\x0b")
    for data in (downgrade, raw.replace(bytes([68,0,1]),bytes([68,0,2])),
                 raw.replace(bytes([70,4,1]),bytes([70,0,1])),raw[:-1],raw+b"\0"):
        check(data != raw,"no mutation")
        bad.write_bytes(data)
        rejected("dotnet",TOOL,"recovery",bad,out)
    bad.write_bytes(downgrade)
    rejected("dotnet",TOOL,"characters",bad,out)
    for old in ("v11","v3","v1"):
        low = folder / "old.json"
        low.write_bytes(plan.read_bytes().replace(b"give.entries.v12",b"give.entries."+old.encode()))
        rejected("dotnet",HOST,"--serve",low)
        rejected("dotnet",TOOL,"recovery",low,folder / "bad.gasm")
    for a,b in (("error(%2)","error(%1, %2)"), ("bytes = value.default","i32 = value.default"),
                ("value.default(%2)","value.default(%3)"),("checked.recovery.1","checked.characters.1")):
        data = text.read_text().replace(a,b)
        check(data != text.read_text(),"missing corruption")
        listing.write_text(data)
        rejected("dotnet",TOOL,"recovery",listing,out)
    check(not out.exists(),"malformed model left output")
    print(f"PASS handwritten recovery model, independent binary, {len(rows)} replies per mode, damaged and retired encodings")


def programs(folder):
    src = source(folder,"Trial","""namespace Trial;
public record Parsed { int code; bytes data; }
private record Item { int key; int cost; }
public int ItemOK(int n){return Attempt(Item(n,40/n)).ok;}
private Parsed PublishBytes(BytesResult b){return Parsed(b.error,b.value);}
private UIntResult Divide(uint n){return Attempt(24U/n);}
public Parsed Parse(string s){return PublishBytes(Attempt(Unhex(s)));}
public uint Quotient(uint n){return Divide(n).value;}
public int Present(int n){return Optional(n!=0,40/n).value;}
public int Fallback(int n){return Recover(10/n,6/(n-1));}
public bool Test(int n){return Attempt(42/n==0).value;}
public bit Digit(int n){return Attempt((bit)n).value;}
public char Letter(int n){return Attempt((char)n).value;}
public ulong Whole(int n){return Attempt((ulong)n).value;}
""")
    plan, listing, raw, restored = (folder / ("Trial." + ext) for ext in ("json","gasm","gmb","rebuilt.json"))
    names = ["ItemOK","Quotient","Present","Fallback","Test","Digit","Letter","Whole"]
    exports = [part for name in names for part in ("--entry","Trial."+name)]
    plan.write_bytes(run("dotnet",LIBRARY,"package","--record-entry","Trial.Parse",*exports,src))
    for a,b in ((plan,listing),(listing,raw),(raw,restored)):
        run("dotnet",TOOL,"recovery",a,b)
    model = listing.read_text()
    for op in ("error(","value.default(","recover(","optional.value("):
        check(op in model,op)
    rows = []
    for value,code,payload in (("",0,""),("01",0,"AQ=="),("aBff",0,"q/8="),("  ",5,""),("f",5,""),("0Z",5,"")):
        rows.append(("Trial.Parse",[value],dict(type="Parsed",fields=dict(code=str(code),data=payload)),None))
    for n in [-1,0,1,2,65,0xd800,0x1f3b8,0x110000]:
        args = [str(n)]
        if n >= 0:
            rows.append(("Trial.Quotient",args,str(24//n if n else 0),None))
        for name,result in [
            ("ItemOK","1" if n else "0"), ("Present",str(40//n if n else 0)),("Fallback",str(10//n if n else -6)),
            ("Test",n>42), ("Digit","1" if n==1 else "0"),
            ("Letter",chr(n) if 0<=n<=0x10ffff and not 0xd800<=n<=0xdfff else "\0"),
            ("Whole",str(max(0,n)))
        ]:
            rows.append(("Trial."+name,args,result,None))
    for path in (plan,restored):
        call(path,rows)
    # A named record can own the contextual spelling. It does not acquire
    # hidden fields, and private outcome types are not newly exported.
    old = source(folder,"User","""namespace User;
private record CharResult {int key;}
public int X(int n){return CharResult(n).key;}
""")
    normal = run("dotnet",LIBRARY,"package",old)
    check(json.loads(normal)["schema"]=="give.entries.v3","changed ordinary package")
    plan.write_bytes(normal)
    call(plan,[("User.X",["7"],"7",None)])
    plan.write_bytes(normal.replace(b"give.entries.v3",b"give.entries.v12"))
    rejected("dotnet",HOST,"--serve",plan)
    for body,code in [
        ("public IntResult X(int n){return Attempt(1/n);}","GV4011"),
        ("internal int Use(BytesResult b){return b.ok;} public int X(){return 1;}","GV4011"),
        ("record Item {int n;} public ItemResult X(int n){return Attempt(Item(n));}","GV4011"),
        ("ordered log int Save(int n); record Item {int n;} public int X(int n){return Attempt(Item(Save(n))).ok;}","GV4003"),
        ("read int Load(); public int X(int n){return Recover(Load(),n);}","GV4003")
    ]:
        src = source(folder,"Trial","namespace Trial; "+body)
        run("dotnet",LIBRARY,"package",src,reject=code)
    print(f"PASS {len(rows)} requests per mode in both packages, typed defaults, private helpers, exports, record and effect boundaries")


def bundles(folder):
    spec = importlib.util.spec_from_file_location("tools",PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    # Rebuild the pre-observation fixture with the Give schema. A scalar
    # attempt still needs the same plan and source marker.
    old = source(folder,"Sample","namespace Sample; public int main(int n){return Attempt(12/n).error;}",
                 [dict(input="0",value="2")])
    for flags in ((),("--rebuild-original",)):
        data = run("dotnet",LIBRARY,"project-plan",*flags,old)
        check(sha256(data).hexdigest()=="1068a76f745867feae428898b93f823c77588b2807f31e9dda48fbd619ea3fc2",
              "old scalar plan changed")
        check(run("dotnet",LIBRARY,"project-bundle-schema",*flags,old).strip()==b"give.bundle.v1","old bundle")
    sample = ROOT / "examples/text/HexInput.gv"
    for src in (old,sample):
        archive = folder / (src.name+".zip")
        run(sys.executable,PREVIEW,"bundle",src,archive)
        run(sys.executable,PREVIEW,"verify",archive)
    with ZipFile(archive) as z:
        files = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
        check(json.loads(z.read("bundle.json"))["schema"]=="give.bundle.v16","retained bundle")
        plan = z.read("plan.json")
        check(json.loads(plan)["schema"]=="give.entries.v12","console program")
    low = folder / "previous.zip"
    low.write_bytes(tools.bundle(sample.name,files,plan,"give.bundle.v15"))
    run(sys.executable,PREVIEW,"verify",low,reject="give verify failed")
    run("dotnet",LIBRARY,"project-plan","--legacy-text",sample,reject="GV2078")
    single = source(folder,"Show","""namespace Show; import Give.Console;
public int main(int n){Console.WriteLine(FormatInt(Recover(10/n,3)));return 0;}""")
    run("dotnet",LIBRARY,"project-plan","--rebuild-original",single,reject="GV2078")
    print("PASS unchanged scalar plan and bundle, retained console, strict legacy and relabel rejection")


if __name__ == "__main__":
    with TemporaryDirectory() as scratch:
        folder = Path(scratch)
        direct(folder)
        programs(folder)
        bundles(folder)
