"""Run B only. Alternate engines on one freshly generated tree with warm caches."""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import statistics
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path[:0] = [str(HERE.parent / p) for p in ('FclonesReference', 'Fclones')]
import run as upstream
import measure as port


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def compare(scale, count):
    build = json.loads((upstream.WORK / 'build.json').read_bytes())
    binary = upstream.WORK / 'target/release'
    if build['revision'] != port.PIN or any(sha(binary / n) != build['binaries'][n]
                                           for n in ('fclones', 'discovery')):
        raise ValueError('Rebuild the pinned reference')
    out = Path(tempfile.mkdtemp(prefix='alternating-', dir=ROOT / 'tmp'))
    tree = out / scale
    upstream.generate(tree, scale)
    groups, manifest = upstream.inspect(tree)
    report, log, _ = upstream.invoke(upstream.command(tree, 'probe', 2))
    upstream.check(tree, report, groups, manifest, True)
    probe = upstream.probe_counts(log)
    limit = probe['suffix_threshold']
    profile = 'ssd' if limit == 65536 else 'other'
    model = upstream.work_model(manifest, limit, upstream.SCALES[scale])
    if any(probe[key] != model[key] for key in ('prefix_hashes', 'suffix_hashes', 'full_hash_bytes')):
        raise ValueError('Reference stages differ from model')
    if upstream.digest(groups) != port.DIGESTS[scale]:
        raise ValueError('Canonical groups differ from fixture oracle')
    labels = ['B-sha256', 'cil-groups', 'B-metro', 'cil-files', 'host-groups']
    rows = []
    for trial in range(count + 1):
        # Every engine runs once per block. Rotate both position and direction.
        order = labels[trial % len(labels):] + labels[:trial % len(labels)]
        for label in order[::1 if trial % 2 else -1]:
            if label.startswith('B-'):
                result, _, costs = upstream.invoke(upstream.command(tree, label, 2))
                upstream.check(tree, result, groups, manifest, label == 'B-sha256')
                wall = costs['process_ns'] / 1e6
                cpu = (costs['user_s'] + costs['system_s']) * 1000
                rss = costs['peak_rss_bytes']
            else:
                engine, schedule = label.split('-')
                metrics, wall, costs = port.sample(tree, scale, profile, (2, schedule, engine))
                if (metrics['threshold'], metrics['prefixFiles'], metrics['suffixFiles'],
                    metrics['fullBytes']) != (limit, probe['prefix_hashes'], probe['suffix_hashes'],
                                             probe['full_hash_bytes']):
                    raise ValueError('Port work differs from reference')
                cpu = (costs['userSeconds'] + costs['systemSeconds']) * 1000
                rss = costs['peakRssBytes']
            rows.append(dict(trial=trial, variant=label, wallMs=wall, cpuMs=cpu, peakRSS=rss))
    if upstream.inspect(tree) != (groups, manifest):
        raise ValueError('Fixture changed')
    medians = {label: {key: statistics.median(row[key] for row in rows
                                             if row['trial'] and row['variant'] == label)
                       for key in ('wallMs', 'cpuMs', 'peakRSS')} for label in labels}
    files = [*port.APP.glob('*.dll'), binary / 'fclones', binary / 'discovery', Path(__file__)]
    evidence = dict(schema='monadsharp.files.v1', track='B', workersPerPool=2, warmupTrial=0,
                    scale=scale, manifest=upstream.digest(manifest), oracle=upstream.digest(groups),
                    model=model, profile=profile, os=platform.platform(), hardware=upstream.hardware(),
                    dotnet=subprocess.check_output(['dotnet', '--version'], text=True).strip(),
                    upstream=build, hashes={path.name: sha(path) for path in files},
                    rows=rows, medians=medians)
    path = out / 'evidence.json'
    path.write_text(json.dumps(evidence, indent=2) + '\n')
    print(json.dumps(medians, indent=2))
    print(path)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--scale', choices=upstream.SCALES, default='small')
    parser.add_argument('--repeat', type=int, choices=range(1, 101), default=5, metavar='N')
    args = parser.parse_args()
    compare(args.scale, args.repeat)
