"""Untimed boundary probes for numeric lowering. No rows enter the time comparison."""
from collections import Counter
from itertools import product
from pathlib import Path
import subprocess
import tempfile
import shutil
import sys

from capture import c, ENV, LAB, OPTS, build
from fixtures import csv, MAX, MIN, COUNT


def checked(x):
    return (0, x) if MIN <= x <= MAX else (1, 0)


def narrowed(x):
    return (0, x) if -(1 << 31) <= x < 1 << 31 else (1, 0)


def divided(x, y):
    if not y:
        return 2, 0
    return checked((abs(x) // abs(y)) * (-1 if (x < 0) != (y < 0) else 1))


def shift(x, n):
    if not 0 <= n < 64:
        return 3, 0
    return 0, ((x << n) - MIN) % (1 << 64) + MIN


def serial(x, y, n, _):
    failure, value = divided(x, y)
    if failure:
        return failure, 0
    return (0, value) if n else (4, 0)


def joined(x, y, n, branch):
    failure, value = divided(x, y)
    if failure:
        return failure, 0
    if branch:
        return checked(value + value)
    if n:
        return (1, 0) if value == MIN else (0, 0)
    return 4, 0


def bounded(x, y, n, _):
    if n:
        return (4, 0) if x < 0 or x > 65535 else narrowed(x)
    return narrowed(x)


def require_order(x, y, n, _):
    if not n:
        return 4, 0
    fail, v = divided(x, y)
    if fail:
        return fail, 0
    return checked(v + 1) if v >= 0 else (4, 0)


def quotient_bound(x, y, n, b):
    if not b:
        return 4, 0
    failure, q = divided(x, y)
    if failure:
        return failure, 0
    return (0, q) if -301 < q <= 300 and n != 0 else (4, 0)


def cases():
    return {
        "restricted": ("""
          var a = q.x * q.x;
          return Require(q.x >= -300 && q.x <= 300, a);
        """, lambda x,y,n,b: checked(x*x) if -300 <= x <= 300 else (4,0)),
        "alternate": ("""
          var a = q.x * q.x;
          return if (q.b != 0) { Require(q.x >= -300 && q.x <= 300, a) } else { a };
        """, lambda x,y,n,b: checked(x*x) if not b or -300 <= x <= 300 else (4,0)),
        "narrow": ("""
          var small = Widen(Narrow(q.x));
          return if (q.n != 0) { Require(q.x >= 0 && q.x <= (1 << 16) - 1, small) } else { small };
        """, bounded),
        "shared": ("""
          var v = q.x / q.y;
          var a = if (q.b != 0) { v } else { v };
          return a + (if (q.b != 0) { v } else { Require(q.n != 0, Widen(0) - v) });
        """, joined),
        "serial": ("""
          var v = q.x / q.y;
          return Require(q.n != 0, v);
        """, serial),
        "predicate": ("""
          var v = q.x / q.y;
          return Require(q.n != 0 && v >= 0, v + 1);
        """, require_order),
        "shift": ("""
          var a = q.x << Narrow(q.n);
          return if (q.b != 0) { Require(q.n >= 0 && q.n <= 63, a) } else { a };
        """, lambda x,y,n,b: (4,0) if b and not 0 <= n <= 63 else
             (1,0) if narrowed(n)[0] else shift(x,n)),
        "constant": ("""
          return if (q.b != 0) { (Widen(1) << 62) * 2 } else { q.x };
        """, lambda x,y,n,b: (1,0) if b else (0,x)),
        "quotient_bound": ("""
          var v = q.x / q.y;
          return Require(q.b != 0 && -301 < v && v <= 300 && q.n != 0, v);
        """, quotient_bound),
        "reversed": ("""
          return if (301 > q.x && -300 <= q.x) { q.x * q.x } else { q.b };
        """, lambda x,y,n,b: (0,x*x if -300 <= x < 301 else b)),
        "extreme": ("""
          var lo = Widen(1) << 63;
          var hi = (Widen(1) << 62) - 1 + (Widen(1) << 62);
          return Require(q.x > lo && q.x < hi, q.x + 1);
        """, lambda x,y,n,b: (0,x+1) if MIN < x < MAX else (4,0)),
        "impossible": ("""
          var lo = Widen(1) << 63;
          return if (q.x < lo && q.x >= 1) { q.x / q.y } else { q.n };
        """, lambda x,y,n,b: (0,n)),
        "serial_alias": ("""
          var first = q.x / q.y;
          var a = Widen(Narrow(q.n));
          return Require(a >= 0 && a < 64, q.b);
        """, lambda x,y,n,b: divided(x,y) if divided(x,y)[0] else
             (1,0) if narrowed(n)[0] else (0,b) if 0 <= n < 64 else (4,0)),
        "dormant": ("""
          var v = q.x / q.y;
          return if (q.n != 0) { v } else {
            if (q.b == 0) { Widen(12) } else { v }
          };
        """, lambda x,y,n,b: divided(x,y) if n or b else (0,12)),
    }


def labels(oracle):
    values = [MIN, MIN+1, -(1 << 32), -(1 << 31), -301, -300, -1, 0, 1,
              300, 301, 65535, 65536, (1 << 31)-1, (1 << 31), MAX]
    data = [(*args, *oracle(*args)) for args in product(values, (MIN,-3,-2,-1,0,1,2,MAX),
                                                       (MIN,-1,0,1,31,63,64,MAX), (0,-1))]
    c.need(len(data) == COUNT, "changed boundary matrix")
    return data


def run(base):
    lab = LAB/"old" if base is None else base
    compiler = c.LIBRARY if base is None else lab/"compiler/bin/Library/release/Monad.Library.dll"
    checker = c.OUT/"control/Measure" if base is None else lab/"control/Measure"
    if not checker.exists():
        build(["dotnet", "publish", c.HERE/"Host", *OPTS, "--artifacts-path", lab/"build-control",
               "-o",lab/"control","-r","osx-arm64","--self-contained","true",
               "-p:RuntimeFrameworkVersion=10.0.16", "-p:ArchiveRoot="+str(lab/"source")])
    results = {}
    with tempfile.TemporaryDirectory(dir=LAB) as name:
        tmp = Path(name)
        shutil.copytree(c.OUT/"route/jit", tmp/"jit")
        for case, (body, oracle) in cases().items():
            prefix = "serial " if case in ("serial", "serial_alias") else ""
            (tmp/"Probe.gv").write_text("record Query {long x;long y;long n;long b;} " +
                                       prefix+"long main(Query q){"+body+"}")
            project = tmp/"Probe.gv.json"
            project.write_text('{"schema":"give.project.v3","source":"Probe.gv"}')
            plan = tmp/"plan.json"
            plan.write_bytes(subprocess.check_output(["dotnet",compiler,"project-plan",project],env=ENV))
            kernel = tmp/case
            build(["dotnet",compiler,"build-pipeline",plan,kernel])
            shutil.copyfile(kernel/"GiveNumeric.dll",tmp/"jit/GiveNumeric.dll")
            data = labels(oracle)
            path = tmp/"challenge.csv"
            path.write_bytes(csv(data))
            arms = ([checker,path,1,0,plan,"checked"], [checker,path,1,0,plan,"proof"],
                    [tmp/"jit/Measure",path,1,0],
                    ["node",c.HERE/"Host/measure.cjs",kernel/"GiveNumeric.wasm",path,1,0])
            for arm in arms:
                subprocess.run(list(map(str,arm)),env=ENV|c.CONTROLS,check=True,timeout=60,
                               stdout=subprocess.DEVNULL)
            results[case] = dict(plan=c.sha(plan),input=c.sha(path),counts=Counter(r[4] for r in data))
            print("PASS",case,results[case]["counts"],flush=True)
    normalized = {key:dict(row,counts={str(k):v for k,v in row["counts"].items()})
                  for key,row in results.items()}
    c.need(c.read(Path(__file__).with_name("guarded.json")) == normalized, "changed probe work")
    c.save(lab/"guarded.json",results)


if __name__ == "__main__":
    run(LAB/sys.argv[1] if len(sys.argv) > 1 else None)
