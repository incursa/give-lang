#!/bin/sh
# After stage.py, use an archive-specific working directory with no previous revision's output.
set -eu
cd "$(dirname "$0")/../.."
revision=${1:?Pass the short or full lowercase source revision}
archive=${2:?Pass the path to the original uncompressed source tar}
python3 -B Benchmarks/Survey/test_series.py
python3 -B - "$revision" "$archive" <<'PY'
import json
from pathlib import Path
import sys
sys.path.insert(0, 'Benchmarks/Survey')
from series import revision_info, machine, digest, check
revision, archive = sys.argv[1], Path(sys.argv[2])
manifest = dict(revision_info(archive, revision), source_sha256=digest(archive.read_bytes()), host=machine())
capture = Path('tmp/survey/identity.json')
capture.parent.mkdir(parents=True, exist_ok=True)
if capture.exists():
    check(json.loads(capture.read_bytes()) == manifest, "changed revision, driver or host. Use fresh staging")
else:
    check(not (capture.parent / "runs.jsonl").exists(), "stage a fresh archive before the first baseline run")
    capture.write_text(json.dumps(manifest, indent=2) + '\n')
PY
python3 -B Benchmarks/Survey/run.py --series-revision "$revision" --resume
python3 -B Benchmarks/Survey/series.py --revision "$revision" --archive "$archive"
python3 -B Benchmarks/Survey/series.py --revision "$revision" --archive "$archive" --verify
