"""Exercise reference-only points and validate replay traces."""
import json, sys, subprocess, shutil
from pathlib import Path
if sys.argv[1]=='extra':
    sys.path.insert(0,'Benchmarks/TaskBench')
    import extra
    tb=extra.tb
    checked=json.loads(Path('tmp/survey/tasks.out').read_bytes())
    tb.require(tb.PIN==checked['pin'],'unexpected archived revision')
    for item in (tb.OMP,extra.LIB):
        tb.require(tb.sha(item)==checked['sha256'][str(item)],'archived executable changed')
    print(json.dumps(dict(samples=extra.SAMPLES, cases=[extra.case(8192,0.0),
        extra.case(1048576,0.0),extra.case(0,1.0),extra.case(0,2.0)])))
elif sys.argv[1]=='traces':
    root=Path('tmp/traces')
    root.mkdir(exist_ok=True)
    for case in ['mixed','unique','zeros']:
        data=case+'.dat'
        shutil.copyfile(Path('tmp/dedup-reference/inputs')/data,root/data)
        for cuts in ['serial','pthreads']:
            subprocess.run(['dotnet','tmp/dedup/bin/Dedup.dll','encode','--input',root/data,
                '--output',root/'output.ddp','--cuts',cuts,'--trace',root/(cuts+'-'+case+'.trace')],check=True)
            (root/'output.ddp').unlink()
else: sys.exit('unknown mode')
