"""Interleaved fresh encodes with a pinned PARSEC archive and decision oracle."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import random
import statistics
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Benchmarks/DedupReference'))
import run as reference

DLL = ROOT / 'tmp/dedup/bin/Dedup.dll'
SCHEDULES = ['window', 'rolling', 'owned', 'adaptive']


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def launch(command, cwd):
    start = time.perf_counter_ns()
    output = subprocess.check_output(command, cwd=cwd, timeout=90)
    return time.perf_counter_ns() - start, output


def measure(case, workers, repeats, rng, folder):
    src = reference.WORK / 'inputs' / (case + '.dat')
    archive = folder / 'out.ddp'
    ref = reference.WORK / 'bin/pthreads'
    native = [ref, '-c', '-p', '-v', '-t', '2', '-i', '../inputs/' + src.name, '-o', archive.name]
    launch(native, folder)
    golden = archive.read_bytes()
    archive.unlink()
    stats = reference.verify(src.read_bytes(), golden)
    decisions = reference.PTHREADS[case]
    if stats['decisions_sha256'] != decisions:
        raise ValueError('Pinned decisions differ')
    rows = []
    for block in range(repeats):
        order = [(s, n) for n in workers for s in SCHEDULES] + [('pthreads', 8)]
        rng.shuffle(order)
        for schedule, n in order:
            row = dict(schedule=schedule, workers=n, block=block)
            if schedule == 'pthreads':
                row['process_ns'], _ = launch(native, folder)
            else:
                command = ['dotnet', DLL, 'encode', '--input', src, '--output', archive,
                           '--mode', 'cil', '--cuts', 'pthreads', '--workers', str(n),
                           '--window', '64', '--schedule', schedule]
                row['process_ns'], output = launch(command, folder)
                result = json.loads(output)
                if not (result['verified'] and result['schedule'] == schedule and
                        result['workers'] == n and result['decisions_sha256'] == decisions and
                        result['compressions'] == stats['literals'] and result['chunks'] == stats['chunks']):
                    raise ValueError('Work mismatch')
                m = result['metrics']
                if schedule != 'window' and m['inline_kernels'] + m['dispatched_kernels'] != stats['chunks'] + stats['literals']:
                    raise ValueError('Kernel accounting differs')
                row['encode_ns'] = round(m['encode_ticks'] * 1e9 / m['frequency'])
                row['result'] = result
            if archive.read_bytes() != golden:
                raise ValueError(f'Archive mismatch: {case} {row}')
            archive.unlink()
            rows.append(row)
    return dict(case=case, inputSha256=digest(src), archiveSha256=hashlib.sha256(golden).hexdigest(),
                decisionSha256=decisions, chunks=stats['chunks'], literals=stats['literals'], rows=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repeat', type=int, default=5)
    parser.add_argument('--workers', nargs='+', type=int, default=[2, 8])
    parser.add_argument('--cases', nargs='+', choices=reference.PTHREADS, default=['simdev','unique','mixed','zeros'])
    args = parser.parse_args()
    if args.repeat < 1 or len(set(args.workers)) != len(args.workers) or not all(1 <= n <= 256 for n in args.workers):
        parser.error('Need positive repeats and distinct widths in 1..256')
    manifest = json.loads((reference.WORK/'build.json').read_bytes())
    if (manifest['revision'] != reference.PIN or
            digest(reference.WORK/'bin/pthreads') != manifest['binary_sha256']['pthreads']):
        raise ValueError('Rebuild the pinned native reference')
    artifacts = list(DLL.parent.glob('*.dll')) + [reference.WORK/'bin/pthreads', Path(__file__)]
    report = dict(schema='monad.stream-comparison.v1', reference=reference.PIN, seed=21, track='B',
                  host=platform.platform(), machine=platform.machine(), cpus=os.cpu_count(),
                  sdk=subprocess.check_output(['dotnet','--version'], text=True).strip(),
                  runtimes=[s.split()[1] for s in subprocess.check_output(['dotnet','--list-runtimes'], text=True).splitlines()
                            if s.startswith('Microsoft.NETCore.App ')], zlib=manifest['zlib_runtime'],
                  sha256={p.name:digest(p) for p in artifacts}, runs=[],
                  timing='Fresh processes, warm filesystem. Managed process includes verification. Native -p -t2 has 8 stage threads. Compare managed encode_ns separately.')
    rng = random.Random(report['seed'])
    with tempfile.TemporaryDirectory(dir=reference.WORK) as path:
        for case in args.cases:
            trial = measure(case, args.workers, args.repeat, rng, Path(path))
            report['runs'].append(trial)
            for n in args.workers:
                for s in SCHEDULES:
                    rows = [r for r in trial['rows'] if r['workers']==n and r['schedule']==s]
                    print(case, n, s, 'median encode ms', round(statistics.median(r['encode_ns'] for r in rows)/1e6, 2), file=sys.stderr)
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
