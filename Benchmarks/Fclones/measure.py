"""Exploratory timings for the generated track 24 fixture family."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import statistics
import subprocess
import sys
import tempfile
import time

HERE = Path(__file__).resolve().parent
TMP = HERE.parents[1] / 'tmp'
APP = TMP / 'fclones/app'
PIN = 'a74f90d293e05856d19a4c0ac2b29b46ef16cf23'
BLOCKS = {'small': 1, 'mixed': 32, 'medium': 128}
DIGESTS = {
    'small': '9c383c6472a8a174aa0041de8646f529b4fc565e77ebb47c0cbe40f56b03e820',
    'mixed': '6bf440db302c9c6e6270d794bd4f550c48d9e55203a96ce2c064537604f1f045',
    'medium': '1f7f8ac025738148de8b09efa6e43f77162ed58ad068ed269e678d5b66064db1',
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def compact(obj):
    return json.dumps(obj, separators=(',', ':')).encode()


def inspect(root, scale):
    manifest, by_bytes = [], {}
    for path in sorted(root.rglob('*')):
        if path.is_file():
            data = path.read_bytes()
            name = path.relative_to(root).as_posix()
            manifest.append([name, len(data), sha(data)])
            if data:
                by_bytes.setdefault(data, []).append(name)
    expected = sorted(sorted(group) for group in by_bytes.values() if len(group) > 1)
    if sha(compact(expected)) != DIGESTS[scale] or len(manifest) != BLOCKS[scale] * 60:
        raise ValueError('unexpected input or oracle drift')
    return dict(files=len(manifest), bytes=sum(row[1] for row in manifest),
                manifestSha256=sha(compact(manifest)), reportSha256=DIGESTS[scale])


def sample(root, scale, profile, variant, repeat=0):
    workers, mode, engine = variant
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT=str(workers), FCLONES_VERIFY_TRACE='0')
    cmd = ['dotnet', str(APP / 'Fclones.dll'), str(root), str(workers), profile, mode, engine]
    if repeat:
        cmd.append(str(repeat))
    # Match reference collection. Reap this process once for per-sample
    # CPU and peak RSS. Exclude reading the captured streams from the timer.
    with tempfile.TemporaryFile(dir=TMP) as out, tempfile.TemporaryFile(dir=TMP) as err:
        start = time.perf_counter_ns()
        with subprocess.Popen(cmd, env=env, stdin=subprocess.DEVNULL, stdout=out, stderr=err) as child:
            _, status, usage = os.wait4(child.pid, 0)
            wall = (time.perf_counter_ns() - start) / 1e6
            child.returncode = os.waitstatus_to_exitcode(status)
        out.seek(0)
        err.seek(0)
        if child.returncode:
            raise RuntimeError(err.read().decode())
        if sha(out.read()) != DIGESTS[scale]:
            raise ValueError('report mismatch')
        metrics = json.load(err)
    cost = dict(userSeconds=usage.ru_utime, systemSeconds=usage.ru_stime,
                peakRssBytes=usage.ru_maxrss * (1 if sys.platform == 'darwin' else 1024))
    n, ssd = BLOCKS[scale], profile == 'ssd'
    expected = dict(paths=58*n, physical=58*n, prefixFiles=57*n, prefixBytes=104448*n,
                    suffixFiles=8*n if ssd else 0, suffixBytes=32768*n if ssd else 0,
                    fullFiles=(13 if ssd else 14)*n, fullBytes=(802818 if ssd else 933890)*n,
                    groups=8*n+1, reportedPaths=18*n, stages=20 if ssd else 17, buckets=n+11,
                    workers=workers, schedule=mode, engine=engine)
    file_reads = sum(expected[k] for k in ('prefixFiles', 'suffixFiles', 'fullFiles'))
    expected.update(mapCalls=1 if mode == 'groups' else expected['stages'],
                    mapItems=expected['buckets'] if mode == 'groups' else file_reads)
    # Each block has 45 distinct prefixes. The common payload contributes
    # one more digest across all blocks. SSD retains four suffix groups.
    decisions = (45 + (4 + 7 if ssd else 8)) * n + 1
    outer = expected['buckets'] if mode == 'groups' else 0
    expected.update(cilKeepCalls=decisions if engine == 'cil' else 0,
                    bucketPlanCalls=int(engine == 'cil' and mode == 'groups'),
                    digestPlanCalls=expected['stages'] if engine == 'cil' else 0,
                    keepPlanCalls=expected['stages'] if engine == 'cil' else 0,
                    planItems=outer + file_reads + decisions if engine == 'cil' else 0)
    if any(metrics[k] != v for k, v in expected.items()):
        raise ValueError((metrics, expected))
    return metrics, wall, cost


def measure(root, scale, profile, count):
    variants = [(1, 'groups', 'cil'), (2, 'files', 'cil'), (2, 'groups', 'cil'),
                (1, 'groups', 'host'), (2, 'groups', 'host')]
    rows = []
    for variant in variants:
        # One extra process per variant both warms the cache and collects
        # separate steady-state samples with its first discovery excluded.
        metrics, _, _ = sample(root, scale, profile, variant, count)
        warm = metrics.pop('kernelMs')
        rows.append(dict(work={k: v for k, v in metrics.items() if not k.endswith('Ms')},
                         A_discoveryMs=[], B_processMs=[], warmDiscoveryMs=warm,
                         phaseMs=[], processUsage=[]))
    for i in range(count):
        for j in range(len(rows)):
            index = (i + j) % len(rows)
            row = rows[index]
            m, wall, cost = sample(root, scale, profile, variants[index])
            if any(m[k] != v for k, v in row['work'].items()):
                raise ValueError('non-deterministic work')
            row['A_discoveryMs'].append(m['discoveryMs'])
            row['B_processMs'].append(wall)
            row['processUsage'].append(cost)
            row['phaseMs'].append([m[k] for k in ('scanMs', 'hashAndGroupMs', 'sortMs')])
    for row in rows:
        row['medianMs'] = {k: statistics.median(row[k]) for k in
                           ('A_discoveryMs', 'B_processMs', 'warmDiscoveryMs')}
    return rows


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--fixtures', type=Path, default=HERE.parent / 'FclonesReference/fixtures.py')
    parser.add_argument('--scale', nargs='+', choices=BLOCKS, default=list(BLOCKS))
    parser.add_argument('--profile', nargs='+', choices=['ssd', 'other'], default=['ssd'])
    parser.add_argument('--repeat', type=int, choices=range(1, 101), default=5, metavar='N')
    args = parser.parse_args()
    subprocess.run(['sh', str(HERE / 'run.sh'), 'build'], check=True)
    work = Path(tempfile.mkdtemp(prefix='fclones-measure-', dir=TMP))
    result = dict(benchmark='Fclones CIL + C#', reference=PIN,
                  originalBase='9c93bc3',
                  mapSources={src: sha((HERE.parents[1] / 'Experiments' / src).read_bytes())
                              for src in ('Computation/MapPlan.cs', 'MapExecution/MapRunner.cs')},
                  collectionSourceSha256=sha((HERE.parents[1] / 'Experiments/Runtime/CollectionExecution.cs').read_bytes()),
                  hash='SHA256', inputs='generated track 24, warm filesystem cache',
                  limitations='Exploratory under contention. No upstream timings in this file.',
                  scopeA='First scan through sorted groups per fresh process, includes first-use JIT',
                  scopeB='Same samples, wall around dotnet including JSON stdout and metrics stderr to temporary files',
                  warm='Separate process per variant with first scan discarded, JSON checked between scans',
                  phaseMs=['scan and size grouping', 'filter, hash and regroup', 'sort and project'],
                  attribution='CIL gates stages and filters digest partitions. C# declares read and pure maps, scans, hashes, groups and reports.',
                  concurrency='CIL uses MapRunner over CollectionExecution.Map. Host calls the collection runtime directly. Width includes the caller. Nested maps run inline.',
                  fixtureSourceSha256=sha(args.fixtures.read_bytes()), repeat=args.repeat,
                  sourceSha256={p.relative_to(HERE).as_posix(): sha(p.read_bytes()) for p in sorted(
                      [*HERE.glob('*.cs'), *HERE.glob('*.csproj'), *HERE.glob('*.py'),
                       *HERE.glob('*.sh'), *HERE.glob('Rules/*')])},
                  dotnetSdk=subprocess.check_output(['dotnet', '--version'], text=True).strip(),
                  runtimes=[line.split(' [')[0] for line in subprocess.check_output(
                      ['dotnet', '--list-runtimes'], text=True).splitlines()],
                  platform=platform.platform(), python=platform.python_version(),
                  assemblySha256={p.name: sha(p.read_bytes()) for p in
                                  (APP / 'Fclones.dll', APP / 'DuplicateRules.dll', APP / 'Monad.Runtime.dll',
                                   APP / 'Monad.MapExecution.dll', APP / 'Monad.Computation.dll')},
                  datasets={})
    for scale in args.scale:
        root = work / scale
        subprocess.run([sys.executable, str(args.fixtures), scale, str(root)], check=True)
        dataset = inspect(root, scale)
        rows = {profile: measure(root, scale, profile, args.repeat) for profile in args.profile}
        if dataset != inspect(root, scale):
            raise ValueError('input contents changed')
        result['datasets'][scale] = dict(**dataset, profiles=rows)
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
