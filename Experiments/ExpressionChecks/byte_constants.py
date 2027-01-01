# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source, transport, projection, immutable storage and independent byte constants."""
import importlib.util
import json
import subprocess
import sys
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, LIBRARY, PREVIEW, ROOT, TOOL, check, run, source
from primitives import HOST, RUNNER, call, rejected

VIEWER = HERE.parent / "PlanViewer/build.py"
WASM = HERE.parent / "PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll"


def direct(folder):
    text = HERE.parent / "ModelLanguage/examples/Binary.gasm"
    binary, plan, listing = (folder / ("Binary." + ext) for ext in ("gmb","json","gasm"))
    for a,b in ((text,binary),(binary,plan),(plan,listing)):
        run("dotnet",TOOL,"bytes",a,b)
    raw = (b"GML\0\x0d\0\0\0\0\0\x01\x0bBinary.Test" +
           bytes([1,0,4,1,95,4,3,0,255,65,1,0]))
    check(binary.read_bytes()==raw and listing.read_bytes()==text.read_bytes(), "direct compact and text")
    wire = json.loads(plan.read_bytes())
    body = wire["bodies"][0]
    check(wire["schema"]=="give.entries.v13" and body["schema"]=="monad.computation.v4" and
          body["exports"][0]["plan"]["steps"][0]["activity"]["bytes"]=="AP9B", "table encoding")
    call(plan,[("Binary.Test",[],"AP9B",None)])
    out = folder / "invalid.json"
    bad = folder / "broken.gmb"
    for content in [raw[:-1],raw[:-4],raw+b" ",raw.replace(b"GML\0\r",b"GML\0\x0c"),
                    raw.replace(b"_\x04",b"_\x03"), raw.replace(b"_\x04\x03",b"_\x04\x83\0")]:
        check(raw!=content,"missing compact mutation")
        bad.write_bytes(content)
        rejected("dotnet",TOOL,"bytes",bad,out)
    for value in ['ff0','0 ','zz','aa bb',r'\u0061a','00'*1048577]:
        listing.write_text(text.read_text().replace("00ff41",value))
        rejected("dotnet",TOOL,"bytes",listing,out)
    for prior in ["characters","recovery"]:
        rejected("dotnet",TOOL,prior,text,out)
        rejected("dotnet",TOOL,prior,binary,out)
        rejected("dotnet",TOOL,prior,plan,folder / "wrong.gmb")
    bad = folder / "old.json"
    bad.write_bytes(plan.read_bytes().replace(b"give.entries.v13",b"give.entries.v12"))
    rejected("dotnet",HOST,"--serve",bad)
    check(not out.exists(),"bad model wrote output")
    # The ordinary plan viewer and hybrid browser consume the inner graph.
    doc = folder / "inner.json"
    wasm = folder / "inner.wasm"
    doc.write_text(json.dumps(body))
    run("dotnet",WASM,"build",doc,wasm)
    viewer = folder / "view.html"
    run(sys.executable,VIEWER,doc,"-o",viewer)
    check("AP9B" in viewer.read_text(),"viewer omitted table")
    for replacement in ("AP9B ", "AB==", "AP9", "???"):
        bad.write_text(doc.read_text().replace("AP9B",replacement))
        rejected("dotnet",WASM,"build",bad,folder / "invalid.wasm")
        p = subprocess.run([sys.executable,VIEWER,bad,"-o",folder/"invalid.html"],capture_output=True)
        check(p.returncode==2 and b"Could not build viewer" in p.stderr, "viewer accepted bad bytes")
    print("PASS handwritten byte model, raw compact payload, JSON and hex, old profiles, viewer and hybrid checks")
    return doc,wasm


def applications(folder):
    docs = []
    for name,result,params,body,cases in [
        ("Raw","bytes","","return Table;", [([],"AP9B",None)]),
        ("Choice","bytes","int n","return if(n==0){Table}else{ReplaceByte(Table,0,n)};",
         [(["0"],"AP9B",None),(["1"],"Af9B",None),(["256"],None,"Overflow")]),
        ("Last","int","int i","return Table[^i];",
         [(["1"],"65",None),(["0"],None,"Bounds"),(["3"],"0",None),(["4"],None,"Bounds")]),
        ("Walk","int","int n","var sum=0;foreach(var b in Table){if(b==n){break;}sum=sum+b;}return sum;",
         [(["0"],"0",None),(["65"],"255",None),(["-1"],"320",None)]),
        ("Share","int","int n","var x=0;for(var i=0;i<n;i++){x=x+Table[i];}return x;",
         [(["0"],"0",None),(["3"],"320",None),(["4"],None,"Bounds")]),
        ("Mix","int","int n","return Recover(Table[n], -1);",
         [(["0"],"0",None),(["1"],"255",None),(["-1"],"-1",None)]),
        ("Join","string","char c","return c + Hex(Table) + c;",
         [([c],c+"00ff41"+c,None) for c in ("\0","🎸","Z","\U0010ffff")]),
    ]:
        src = source(folder,name,f"""namespace Example;
private const bytes Table = Unhex("00ff41");
public {result} main({params}){{{body}}}
""")
        rows = [("Example.main",*row) for row in cases]
        p = folder / (name+".scalar.json")
        p.write_bytes(run("dotnet",LIBRARY,"project-plan",src))
        check(json.loads(p.read_bytes())["schema"]=="give.scalar.v15",name)
        call(p,rows,True)
        docs.append(p)
        if name=="Raw":
            for old,new in [(b"give.scalar.v15",b"give.scalar.v14"),
                            (b"monad.computation.v4",b"monad.computation.v3"),
                            (b"AP9B",b"AB=="),(b"AP9B",b"AP9B "),(b'"AP9B"',b'null')]:
                bad = folder / "bad.plan.json"
                bad.write_bytes(p.read_bytes().replace(old,new))
                rejected("dotnet",RUNNER,bad,"-")
        package = folder / (name+".entries.json")
        package.write_bytes(run("dotnet",LIBRARY,"package",src))
        check(json.loads(package.read_bytes())["schema"]=="give.entries.v13",name)
        call(package,rows)
        restored, text, compact = (folder / (name+"."+ext) for ext in ("back.json","gasm","gmb"))
        for a,b in ((package,text),(text,compact),(compact,restored)):
            run("dotnet",TOOL,"bytes",a,b)
        check(restored.read_bytes().rstrip()==package.read_bytes().rstrip(), "round trip " + name)
        call(restored,rows)
    return docs


def folded(folder):
    for i,(name,data) in enumerate([
        ('Unhex("00FF")',"AP8="),('Unbase64("AP8=")',"AP8="),
        ('Byte(255)',"/w=="),('Utf8("🎸")',"8J+OuA=="),
        ('ReplaceByte(Unhex("abcd"), 1, 0)',"qwA="),
        ('Retain(Utf8("ABC")[1..])',"QkM="),('Unhex("")',""),
        ('ConcatBytes(Byte(65),Byte(66))',"QUI="),
        ('if (true) { Utf8("AB") } else { Unhex("zz") }',"QUI=")
    ]):
        src = source(folder,"Case",f"const bytes Data={name};bytes main(){{return Data;}}")
        doc = json.loads(run("dotnet",LIBRARY,"project-plan",src))
        items = doc["body"]["exports"][0]["plan"]["steps"]
        check(len(items)==1 and items[0]["activity"]["bytes"]==data, (i,doc))
    for value in ['Unhex("0")','Unhex("zz")','Unbase64("AX==")','Byte(-1)',
                  'ReplaceByte(Byte(1),1,3)','Utf8(DecodeUtf8(Byte(255)))']:
        src = source(folder,"Bad",f"namespace Check; public int main(){{return 1;}} private const bytes Bad={value};")
        for mode in ("project-plan","project-check","package"):
            run("dotnet",LIBRARY,mode,src,reject="GV2015")
    src = source(folder,"JoinInt",'namespace Example; public string main(){return "A"+65;}')
    for mode in ("project-plan","package"):
        out = folder / (mode + ".json")
        out.write_bytes(run("dotnet",LIBRARY,mode,src))
        call(out,[("Example.main",[],"A65",None)],mode == "project-plan")
    for value in ['65+"A"','true+"A"',"'a'+'b'"]:
        src = source(folder,"Bad",f"string main(){{return {value};}}")
        rejected("dotnet",LIBRARY,"project-plan",src)
    print("PASS closed decoders and builders, selected branch demand, invalid unused definitions, invariant right-hand int formatting")


def authoring(folder):
    spec = importlib.util.spec_from_file_location("tools",PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    for title,body,result in [("Binary",'const bytes Digits=Byte(2); int Pick(){return Digits[0];}',"int"),
                              ("Append",'''string Pick(){return '🎸' + "a" + '!';}''',"string")]:
        src = source(folder,title,"int main(int n){return n;} "+body,[dict(input="7",value="7")])
        bundle = folder / (title+".zip")
        run(sys.executable,PREVIEW,"bundle",src,bundle)
        run(sys.executable,PREVIEW,"verify",bundle)
        with ZipFile(bundle) as z:
            files = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
            check(json.loads(z.read("bundle.json"))["schema"]=="give.bundle.v17",title)
            plan = z.read("plan.json")
            check(json.loads(plan)["schema"]=="give.scalar.v1","dormant source changed old executable")
        bad = folder / "low.zip"
        bad.write_bytes(tools.bundle(src.name,files,plan,"give.bundle.v16"))
        run(sys.executable,PREVIEW,"verify",bad,reject="give verify failed")
        for flag in ("--legacy-text","--rebuild-original"):
            rejected("dotnet",LIBRARY,"project-plan",flag,src)
        for scoped in (False,True):
            prefix = "namespace Lib; public " if scoped else ""
            lib = source(folder,"Lib",prefix+(body.replace("; int Pick", "; public int Pick") if scoped else body))
            module = folder / "module.json"
            module.write_bytes(run("dotnet",LIBRARY,"pack","Lib",lib))
            check(json.loads(module.read_bytes())["schema"]=="give.module.v8",title)
            client = source(folder,"Client",("namespace App; import Lib; public " if scoped else "") +
                            f"{result} main(){{return Pick();}}")
            digest = sha256(module.read_bytes()).hexdigest()
            run("dotnet",LIBRARY,"link",module,digest,client)
            module.write_bytes(module.read_bytes().replace(b"give.module.v8",b"give.module.v7"))
            run("dotnet",LIBRARY,"link",module,digest,client,reject="pin")
            run("dotnet",LIBRARY,"link",module,sha256(module.read_bytes()).hexdigest(),
                client,reject="metadata does not match")
    sample = ROOT / "examples/text/HexDigit.gv"
    archive = folder / "HexDigit.zip"
    run(sys.executable,PREVIEW,"bundle",sample,archive)
    run(sys.executable,PREVIEW,"verify",archive)
    print("PASS dormant and live source markers, flat/scoped modules, stale pins and seven HexDigit cases")


if __name__=="__main__":
    with TemporaryDirectory() as temp:
        folder = Path(temp)
        run("dotnet","build",HERE.parent/"PlanWasm","-c","Release","-m:2","-v:q")
        graph,wasm = direct(folder)
        docs = applications(folder)
        print(run("node",HERE/"byte_constants.cjs",graph,wasm,*docs).decode(),end="")
        folded(folder)
        authoring(folder)
