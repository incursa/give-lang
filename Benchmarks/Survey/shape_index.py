"""Index this survey's checks using the TaskBench file naming convention."""
import json
from pathlib import Path
import sys
sys.path.insert(0,'Benchmarks')
from TaskBench import run
data=json.loads(Path('tmp/survey/tasks.out').read_text())
if data['pin']!=run.PIN: raise ValueError('unexpected Task Bench revision')
graphs={'-'.join(map(str,shape)):data['graphs'][shape[0]]['check'] for shape in run.SHAPES}
(run.OUT/'checks.json').write_text(json.dumps(dict(upstream=run.URL,commit=run.PIN,graphs=graphs)))
