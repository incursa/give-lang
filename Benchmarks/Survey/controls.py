"""Reuse checked entry points with staged references and archive-local outputs."""
import hashlib, json, os, random, statistics, subprocess, sys, time
from pathlib import Path
task=sys.argv[1]
sys.path.insert(0,str(Path("Benchmarks").resolve()))
def load(path):
    return json.loads(Path(path).read_bytes())
def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()
if task=='cpu':
    import compare as c
    c.RUST=Path(os.getenv("SURVEY_RAYON",str(c.RUST)))
    c.DOTNET=Path('tmp/cpubuild/bin/Cpu/release/Cpu.dll')
    cases=[('csharp','direct',1),('csharp','fused',1),('csharp','parallel',2),
           ('cil','serial',1),('cil','auto',1),('cil','auto',2),
           ('rust','seq',1),('rust','fused',1),('rust','rayon',1),
           ('rust','rayon',2),('rust','dispatch',2)]
    rng=random.Random(1919)
    rows={}
    order=[]
    for _ in range(2):
        rng.shuffle(cases)
        for args in cases:
            key='-'.join(map(str,args))
            order.append(key)
            rows.setdefault(key,[]).append(c.measure(*args,7))
    summary={k:statistics.median(x for row in runs for x in row['ms']) for k,runs in rows.items()}
    print(json.dumps(dict(summary=summary,order=order,rows=rows,
        hashes={str(p):digest(p) for p in [c.RUST,*c.DOTNET.parent.glob('*.dll')]})))
elif task=='pilot':
    expected=Path('Benchmarks/StreamPilot/README.md').read_text().split('```text\n')[1].split('```')[0]
    samples=[]
    for _ in range(6):
        t=time.perf_counter_ns()
        actual=subprocess.check_output(['dotnet','tmp/pilot/bin/StreamPilot/release/StreamPilot.dll'],text=True)
        samples.append((time.perf_counter_ns()-t)/1e6)
        if actual!=expected: raise ValueError('incident history mismatch')
    print(json.dumps(dict(history=actual,warmup=samples[0],ms=samples[1:],median=statistics.median(samples[1:]))))
elif task=='log':
    result=[]
    for blocks in [300,3000]:
        path=Path('tmp/survey/status.log')
        path.write_bytes(b''.join(b'%d example\r\n'%k for k in range(100,600))*blocks)
        times=[]
        for trial in range(6):
            start=time.perf_counter_ns()
            raw=subprocess.check_output(['dotnet','tmp/logbuild/bin/LogScan/release/LogScan.dll',path])
            elapsed=time.perf_counter_ns()-start
            if json.loads(raw)!=dict(other=300*blocks,client=100*blocks,server=100*blocks,trace=None):
                raise ValueError('Log counts differ')
            times.append(elapsed/1e6)
        result.append(dict(records=blocks*500,sha256=digest(path),warmup=times[0],ms=times[1:],median=statistics.median(times[1:])))
    print(json.dumps(result))
elif task=='nativeprofile':
    from DedupNativeProfile import profile_native as p
    old=load('tmp/survey/profile-manifest.json')
    for name,sha in old['instrument_sha256'].items():
        p.require(digest(p.HERE/name)==sha,'stale instrumentation')
    def staged_build(root,mode):
        entry=old['builds'][mode]
        p.require(digest(p.OUT/mode)==entry['binary_sha256'],'stale profile binary')
        return entry
    p.build=staged_build
    sys.argv=['profile_native.py','--repeat','3']
    p.main()
elif task=='taskbench':
    from TaskBench import run as tb
    manifest=load('tmp/survey/task-manifest.json')
    tb.require(manifest['commit']==tb.PIN,'wrong Task Bench revision')
    for path in ('Benchmarks/TaskBench/bridge.cc','Benchmarks/TaskBench/run.py'):
        tb.require(digest(path)==manifest['sourceSha256'][path],path)
    files=[tb.OMP,tb.HOST.parent/'libtbbridge.dylib',tb.HOST,tb.HOST.parent/'Monad.Scheduler.dll']
    data=dict(pin=tb.PIN,sha256={str(x):digest(x) for x in files},sources=tb.sources(True),graphs={})
    for shape in tb.SHAPES:
        g=tb.check(shape)
        rows=[]
        for it in (0,2048):
            row=dict(iterations=it,A=tb.measure_a(shape,it,3,g))
            if shape in tb.SHAPES[:3]:
                row['B']=tb.measure_b(shape,it,3,g,True)
            rows.append(row)
        data['graphs'][shape[0]]=dict(check=g,rows=rows)
    print(json.dumps(data))
else:
    sys.exit('Unknown control')
