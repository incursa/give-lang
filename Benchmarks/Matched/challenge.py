"""Additional untimed boundary checks. No cells, samples or votes enter the campaign."""
import itertools
import random
import subprocess
from collections import Counter
from pathlib import Path

import campaign as c
from fixtures import FAMILIES, EDGES, FAULTS, LO, HI, MAX, MIN, IP, COUNT, csv, oracle

OUT = c.OUT/"challenges"


def probes(family):
    rng = random.Random(7131+FAMILIES.index(family))
    rows = EDGES[family]+FAULTS[family]
    if family=="capacity":
        # Check the boundary on either side of the largest representable reservation.
        for _ in range(300):
            a = rng.randrange(MAX)
            b = rng.randrange(a+1)
            capacity = rng.choice([1,2,3,7,MAX,rng.randrange(1,MAX)])
            required = (a-b+capacity-1)//capacity
            for delta in (-1,0,1):
                rows.append((a,b,capacity,min(MAX,MAX-required+delta)))
            rows.extend([(a,b,0,0),(b,a,0,MAX)])
    elif family=="alpha":
        # Include several exact half ties and all 256 foreground opacities.
        for a,b,d in itertools.product((0,1,127,128,254,255),(0,1,30,127,128,255),(0,1,34,127,128,255)):
            rows.extend([(a,b,255-a,d),(a,b,0,d)])
        for b in range(256):
            rows.extend((255,b,0,d) for d in (0,1,127,254,255))
    elif family=="route":
        for prefix in range(33):
            for net in (0,IP,2**31,0x7f000001,0xabcdef01):
                mask = IP >> prefix
                start, end = net & ~mask, net | mask
                rows.extend((ip,net,prefix,IP) for ip in (start,end,start-1,end+1))
                rows.extend((net,net,bad,0) for bad in (-1,33,63,64,MAX,MIN))
    elif family=="orient":
        points = list(itertools.product((LO,LO+1,-1,0,1,HI-1,HI),repeat=4))
        rng.shuffle(points)
        rows.extend(points[:1700])
        for v in (MAX,MIN,HI+1,LO-1):
            rows.extend([(v,v,v,v),(1,v,0,0),(0,0,v,0),(0,0,0,v)])
    else:
        for y in (1,4,100,400,1582,1600,1700,1800,1900,1999,2000,2100,2400,9999):
            for m in range(1,13):
                rows.extend((y,m,d,1439) for d in (0,1,27,28,29,30,31,32))
        for v in (MAX,MIN,0,-1,10000):
            rows.extend([(v,1,1,0),(2000,v,1,1),(2000,2,v,1),(2000,2,29,v)])
    need = COUNT-len(rows)
    c.need(need>=0, "too many controls")
    for _ in range(need):
        row = list(rng.choice(EDGES[family]))
        row[rng.randrange(4)] = rng.choice([MIN,MAX,LO,HI,-1,0,1,31,32,33,IP])
        rows.append(tuple(row))
    return [(*row,*oracle(family,*row)) for row in rows]


def run():
    OUT.mkdir(exist_ok=True)
    report = dict(schema="give.matched.challenges.v1",pins=c.sha(c.OUT/"pins.json"),
                  cases=[],failures=[])
    for f in FAMILIES:
        fixture = OUT/(f+".csv")
        labels = probes(f)
        fixture.write_bytes(csv(labels))
        # Check the optimized C domain itself for unintended signed overflow,
        # division faults and shift faults on the same adversarial inputs.
        sanitized = OUT/(f+"-checked")
        subprocess.run(["clang","-O2","-std=gnu17","-fsanitize=undefined","-fno-sanitize-recover=all",
                        "-D"+f.upper(), c.HERE/"Reference/control.c",c.HERE/"Host/main.c","-o",sanitized],
                       cwd=c.ROOT,env=c.ENV,check=True)
        case = dict(family=f,sha256=c.sha(fixture),statuses=dict(Counter(str(r[-2]) for r in labels)),arms={})
        report["cases"].append(case)
        for arm in (*c.ARMS,"ubsan"):
            argv = c.command(f,"valid","native" if arm=="ubsan" else arm,True)
            argv[argv.index(str(c.OUT/f/"valid.csv"))] = str(fixture)
            if arm=="ubsan":
                argv[0] = str(sanitized)
            proc = subprocess.run(argv,cwd=c.ROOT,env=c.ENV|c.CONTROLS,capture_output=True,text=True,timeout=120)
            case["arms"][arm] = dict(code=proc.returncode,stdout=proc.stdout,stderr=proc.stderr)
            if proc.returncode or proc.stderr:
                report["failures"].append(dict(family=f,arm=arm,stderr=proc.stderr[:600]))
        c.save(OUT/"checked.json",report)
        print(f,case["statuses"],len(case["arms"]),"arms",flush=True)
    c.need(not report["failures"],report["failures"])


if __name__ == "__main__":
    run()
