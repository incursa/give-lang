"""Build caller controls under tmp/matched/bridge without rewriting the sealed binaries."""
from pathlib import Path
import subprocess
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import campaign as c

HERE = Path(__file__).resolve().parent
OUT = c.OUT/"bridge"
DOMAINS = ("route","alpha","orient","civil")
ARMS = ("aot","cs-aot","native","jagged","array","host-values","host-array")


def hosts():
    text = (c.HERE/"Host/main.c").read_text()
    source = text.replace("static i64 input[2048][4];", "static i64 *input[2048];")
    source = source.replace("i64 *p = input[i], value;", """input[i] = malloc(4 * sizeof(i64));
        if (!input[i]) return 4;
        i64 *p = input[i], value;""")
    call = "answer r = run(p[0],p[1],p[2],p[3]);"
    c.need(text.count(call)==2 and source.count("malloc(")==1,"unexpected caller")
    array = source.replace(call,"answer r; r.status = run_array(p, 4, &r.value);")
    array = array.replace("static i64 *input", "int run_array(const i64 *, int, i64 *);\nstatic i64 *input")
    return {"jagged":source, "array":array}


def build():
    def run(*args):
        subprocess.run(args,check=True,env=c.ENV,cwd=c.ROOT,timeout=180)
    c.need(c.identity()==c.read(c.OUT/"pins.json"), "primary binaries or controls changed")
    OUT.mkdir(exist_ok=True)
    for arm,source in hosts().items():
        (OUT/(arm+".c")).write_text(source)
    for name in DOMAINS:
        d = OUT/name
        d.mkdir()
        cc = ["clang","-std=gnu17","-Wall","-Wextra","-Werror","-O3","-I",c.HERE/"Host"]
        run(*cc, "-D"+name.upper(),"-c",HERE/"bridge.c","-o",d/"bridge.o")
        for arm in ("jagged","array"):
            run(*cc, OUT/(arm+".c"),d/"bridge.o","-o",d/arm)
        for mode in ("values","array"):
            run("dotnet","publish",HERE/"Bridge.csproj","-c","Release","-m:2","-nr:false","-v:q",
                "--source",c.OUT/"feed","-p:NuGetAudit=false","-p:UseSharedCompilation=false",
                "-p:EnableSourceControlManagerQueries=false","-r","osx-arm64","--self-contained","true",
                "-p:RuntimeFrameworkVersion=10.0.16","-p:Transport="+mode.upper(),"-p:ObjectFile="+str(d/"bridge.o"),
                "--artifacts-path",d/("build-"+mode),"-o",d/("host-"+mode))
        print("built",name,flush=True)


if __name__=="__main__":
    build()
