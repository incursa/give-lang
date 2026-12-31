"""Measure checked, warmed CPU-A pairs. Run from a source checkout."""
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

ROOT = Path(__file__).resolve().parents[1]
DOTNET = Path('Benchmarks/Cpu/bin/Release/net10.0/Cpu.dll')
RUST = Path('tmp/rayon-target/release/rust-rayon')
ROUNDS = 8_000_000
ANSWER = 2_918_781_402
ENV = dict(os.environ, DOTNET_TieredCompilation='0', DOTNET_PROCESSOR_COUNT='2')


def run(*cmd):
    return subprocess.check_output([str(x) for x in cmd], cwd=ROOT, env=ENV, text=True).strip()


def sha(file):
    return hashlib.sha256((ROOT / file).read_bytes()).hexdigest()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def compile_controls(rust):
    run('dotnet', 'build', 'Benchmarks/Cpu', '-m:1', '-c', 'Release', '--no-incremental')
    files = [DOTNET, DOTNET.with_name('CpuRules.dll'), DOTNET.with_name('Monad.Runtime.dll')]
    versions = {'sdk': run('dotnet', '--version')}
    if rust:
        versions['rustc'] = run('rustc', '-vV')
        require(not ENV.get('RUSTFLAGS') and not ENV.get('CARGO_ENCODED_RUSTFLAGS'),
                'Remove custom Rust flags or benchmark them separately.')
        run('cargo', 'build', '--locked', '--release', '-j2', '--target-dir', 'tmp/rayon-target',
            '--manifest-path', 'Benchmarks/Rayon/Cargo.toml')
        files.append(RUST)
    return versions, {str(file): sha(file) for file in files}


def measure(engine, variant, workers, reps):
    if engine == 'rust':
        cmd = [str(RUST), str(ROUNDS), str(reps), str(workers), variant]
        data = json.loads(run(*cmd))
        require((data['pair'], data['mode'], data['rounds'], data['workers'], data['pairs']) ==
                (ANSWER, variant, ROUNDS, workers, 1), 'Rust workload mismatch')
        times = [ns / 1e6 for ns in data['samples_ns']]
    else:
        cmd = ['dotnet', str(DOTNET), '--rounds', str(ROUNDS), '--variant', variant,
               '--workers', str(workers), '--repeat', str(reps)]
        data = json.loads(run(*cmd))
        require((data['checksum'], data['variant'], data['rounds'], data['workers']) ==
                (ANSWER, variant, ROUNDS, workers), 'CIL or C# workload mismatch')
        if workers == 2:
            require(data['probe']['gatePassed'], 'Two-worker rendezvous failed')
        times = [x['wallMs'] for x in data['samples']]
    require(len(times) == reps and min(times) > 0, 'Missing samples')
    return dict(argv=cmd, ms=times, raw=data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--with-rust', action='store_true')
    parser.add_argument('--batches', type=int, default=3)
    parser.add_argument('--repeat', type=int, default=11)
    args = parser.parse_args()
    require(1 <= args.batches <= 100 and 1 <= args.repeat <= 1000, 'Invalid sample counts')
    versions, hashes = compile_controls(args.with_rust)
    cases = [('csharp', 'direct', 1), ('csharp', 'fused', 1), ('csharp', 'parallel', 2),
             ('cil', 'serial', 1), ('cil', 'auto', 1), ('cil', 'auto', 2)]
    if args.with_rust:
        cases.extend(('rust', mode, n) for mode, n in
                     [('seq', 1), ('fused', 1), ('rayon', 1), ('rayon', 2), ('dispatch', 2)])
    rng = random.Random(1919)
    data = {}
    order = []
    for _ in range(args.batches):
        rng.shuffle(cases)
        for case in cases:
            name = '-'.join(map(str, case))
            order.append(name)
            data.setdefault(name, []).append(measure(*case, args.repeat))
    summary = {}
    for name, runs in sorted(data.items()):
        ms = sorted(t for r in runs for t in r['ms'])
        cpu = [x['cpuMs'] for r in runs for x in r['raw'].get('samples', [])]
        summary[name] = dict(medianMs=statistics.median(ms), p95Ms=ms[(95 * len(ms) - 1) // 100],
                             medianCpuMs=statistics.median(cpu) if cpu else None)
    machine = run('sysctl', '-n', 'machdep.cpu.brand_string') if sys.platform == 'darwin' else platform.machine()
    manifest = dict(schema='monadsharp.compare.v1', track='A', roundsPerChain=ROUNDS, answer=ANSWER,
                    environment=dict(os=platform.platform(), cpu=machine, logical=os.cpu_count(),
                                     tiered=False, dotnetProcessors=2, python=platform.python_version(),
                                     **versions), flags=vars(args), order=order,
                    revision=run('git', 'rev-parse', 'HEAD'), dirty=bool(run('git', 'status', '--porcelain')),
                    runner=sha(Path(__file__)), artifacts=hashes, results=data, summary=summary)
    tmp = ROOT / 'tmp'
    tmp.mkdir(exist_ok=True)
    path = Path(tempfile.mkdtemp(prefix='cpu-comparison-', dir=tmp)) / 'samples.json'
    path.write_text(json.dumps(manifest, indent=2) + '\n')
    print(json.dumps(summary, indent=2))
    print(path)


if __name__ == '__main__':
    main()
