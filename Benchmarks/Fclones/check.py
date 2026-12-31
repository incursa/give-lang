"""Black-box checks. Only create new files in an isolated generated tree."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
TMP = HERE.parents[1] / 'tmp'
APP = ['dotnet', str(TMP / 'fclones/app/Fclones.dll')]


def run(path, *args, success=True):
    proc = subprocess.run([*APP, str(path), *args], capture_output=True, timeout=30,
                          env=dict(os.environ, DOTNET_PROCESSOR_COUNT='2', FCLONES_VERIFY_TRACE='1'))
    if not success:
        if proc.returncode not in (1, 2) or proc.stdout:
            raise AssertionError((args, proc))
        return
    if proc.returncode:
        raise AssertionError((args, proc.stderr.decode()))
    return json.loads(proc.stdout), json.loads(proc.stderr)


def check_plans(stats, mode, engine, buckets, stages, reads, decisions):
    # Counts belong to completed plans, including serial maps nested in
    # a group. No CIL plans should execute in the direct host control.
    cil = engine == 'cil'
    outer = mode == 'groups'
    expected = dict(bucketPlanCalls=int(cil and outer),
                    digestPlanCalls=stages if cil else 0, keepPlanCalls=stages if cil else 0,
                    planItems=((buckets if outer else 0) + reads + decisions) if cil else 0,
                    cilKeepCalls=decisions if cil else 0)
    for key, value in expected.items():
        if stats[key] != value:
            raise AssertionError((key, value, stats))


def adversaries(root):
    # Whole-byte oracle only for the ordinary files we generate here.
    by_bytes = {}
    def put(name, data):
        path = root / name
        with path.open('xb') as f:
            f.write(data)
        if data and not name.startswith('.'):
            by_bytes.setdefault(data, []).append(name)

    (root / 'nested').mkdir()
    (root / '.ignored').mkdir()
    put('zero', b'')
    put('nested/empty', b'')
    put('only', b'only')
    os.link(root / 'only', root / 'alias-only')
    put('.ignored/only', b'only')
    put('.hidden', b'only')
    os.symlink('only', root / 'sym')
    os.symlink('.', root / 'loop')
    os.symlink('missing', root / 'broken')
    os.mkfifo(root / 'pipe')
    for length in (1, 4095, 4096, 4097, 65535, 65536, 65537, 131073):
        block = hashlib.shake_256(str(length).encode()).digest(length)
        put(str(length), block)
        put(f'nested/{length} copy', block)
        if length == 65537:
            put('wrong middle', block[:32768] + bytes([block[32768] ^ 1]) + block[32769:])
            put('wrong end', block[:-1] + bytes([block[-1] ^ 1]))
            put('wrong head', bytes([block[0] ^ 1]) + block[1:])
        if length == 4096:
            os.link(root / '4096', root / 'alias')
            by_bytes[block].append('alias')
    for name in ('tab\t', 'escaped"\\', 'line\nbreak', '雪'):
        put(name, b'same-content')
    # Equal XOR of distinct prefix/suffix pairs forces a global regroup.
    for name, head, tail in [('ab', b'A', b'B'), ('ba', b'B', b'A'),
                              ('ac', b'A', b'C'), ('bd', b'B', b'D')]:
        put(name, head * 4096 + b' ' * 60000 + tail * 4096)
    return sorted(sorted(names) for names in by_bytes.values() if len(names) > 1)


def snapshot(root):
    records = []
    for path in sorted(root.rglob('*')):
        s = path.lstat()
        checksum = None
        if not path.is_symlink() and path.is_file():
            checksum = hashlib.sha256(path.read_bytes()).hexdigest()
        records.append((path.relative_to(root), s.st_ino, s.st_size, s.st_mode, s.st_mtime_ns, checksum))
    return records


def main():
    subprocess.run(['sh', str(HERE / 'run.sh'), 'build'], check=True)
    work = Path(tempfile.mkdtemp(dir=TMP, prefix='fclones-check-'))
    tree = work / 'inputs'
    tree.mkdir()
    for mode, calls in [('groups', 1), ('files', 0)]:
        groups, stats = run(tree, '2', 'ssd', mode)
        check_plans(stats, mode, 'cil', 0, 0, 0, 0)
        if groups or (stats['mapCalls'], stats['mapItems']) != (calls, 0):
            raise AssertionError(('empty tree', stats))
    expected = adversaries(tree)
    before = snapshot(tree)
    results = []
    for profile in ('ssd', 'other'):
        # 16 boundary files + 3 impostors + 4 escaped names + 4 XOR files.
        prefix = 27
        suffix = 2 * 3 + 2 + 4 if profile == 'ssd' else 0
        full = 2 * 6 + (1 + 2 if profile == 'ssd' else 2 + 4)
        for mode, workers in [('groups', '1'), ('groups', '2'), ('files', '1'), ('files', '2')]:
            for engine in ('host', 'cil'):
                groups, stats = run(tree, workers, profile, mode, engine, '1')
                if groups != expected:
                    raise AssertionError((groups, expected))
                want = dict(prefixFiles=prefix, suffixFiles=suffix, fullFiles=full,
                            paths=30, physical=28, buckets=11, groups=9, reportedPaths=21)
                # 10 non-singleton sizes, 7 full stages and 4 SSD tails.
                stages = 21 if profile == 'ssd' else 17
                want.update(stages=stages, skippedStages=33-stages,
                            mapCalls=1 if mode == 'groups' else stages,
                            mapItems=11 if mode == 'groups' else prefix + suffix + full)
                check_plans(stats, mode, engine, 11, stages, prefix + suffix + full,
                            28 if profile == 'ssd' else 24)
                for key, value in want.items():
                    if stats[key] != value:
                        raise AssertionError((key, value, stats))
                results.append([profile, mode, workers, engine, prefix, suffix, full])
    if snapshot(tree) != before:
        raise AssertionError('inputs changed')

    # Huge sparse files share only a prefix. A full read would be a rule error.
    sparse = work / 'sparse'
    sparse.mkdir()
    for length in (64 * 1024 * 1024, 2**31 + 71):
        for tail in (b'A', b'B'):
            with (sparse / (str(length) + tail.decode())).open('xb') as f:
                f.seek(length - 1)
                f.write(tail)
    groups, stats = run(sparse, '2', 'other', 'groups', 'cil')
    check_plans(stats, 'groups', 'cil', 2, 4, 8, 6)
    if groups or (stats['prefixBytes'], stats['suffixBytes'], stats['fullBytes']) != (16384, 16384, 0):
        raise AssertionError(stats)
    # All singleton sizes skip every callback even though Discover runs.
    singles = work / 'singles'
    singles.mkdir()
    for length in range(1, 129):
        with (singles / str(length)).open('xb') as f:
            f.write(b'Z' * length)
    for mode, calls, items in [('groups', 1, 128), ('files', 0, 0)]:
        groups, stats = run(singles, '2', 'ssd', mode, 'cil')
        check_plans(stats, mode, 'cil', 128, 0, 0, 0)
        if groups or (stats['cilInvocations'], stats['stages'], stats['skippedStages']) != (128, 0, 384):
            raise AssertionError(stats)
        if (stats['mapCalls'], stats['mapItems']) != (calls, items):
            raise AssertionError(stats)

    # A single bucket has plenty of file work but no independent sibling.
    # Interleave pairs and decoys so a completion-order digest array fails.
    hot = work / 'hot'
    hot.mkdir()
    oracle = {}
    for copy in range(3):
        for index in range(32):
            name = f'{copy}-{index:02}'
            block = hashlib.shake_256(bytes([index])).digest(65536)
            if copy == 2:
                block = block[:-1] + bytes([block[-1] ^ 1])
            with (hot / name).open('xb') as f:
                f.write(block)
            oracle.setdefault(block, []).append(name)
    expected = sorted(sorted(group) for group in oracle.values() if len(group) > 1)
    for mode, calls, items in [('groups', 1, 1), ('files', 3, 256)]:
        groups, stats = run(hot, '2', 'ssd', mode, 'cil', '3')
        check_plans(stats, mode, 'cil', 1, 3, 256, 32 + 64 + 32)
        if groups != expected or (stats['mapCalls'], stats['mapItems']) != (calls, items):
            raise AssertionError(stats)
        if (stats['prefixFiles'], stats['suffixFiles'], stats['fullFiles']) != (96, 96, 64):
            raise AssertionError(stats)
    run(tree, '0', success=False)
    run(tree / 'missing', success=False)
    run(tree / 'loop', success=False)
    run(tree / 'only', success=False)
    print(json.dumps(dict(ok=True, cases=results, traceChecked=True, planRoundTrips=True, unchanged=True, hotPairs=32,
                          sparseBytes=[16384, 16384, 0], rejected=4, emptyTree=True, singletonSkips=384)))


if __name__ == '__main__':
    main()
