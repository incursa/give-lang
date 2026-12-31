"""Cross-check full reference and port reports before interpreting any timings."""
import argparse
import hashlib
import json
from pathlib import Path


def require(condition, context):
    if not condition:
        raise ValueError(f'Unmatched work in {context}')


def index(rows, fields, context):
    keyed = {tuple(r[k] for k in fields): r for r in rows}
    require(rows and len(rows) == len(keyed), context)
    return keyed


def dedup(reference, port):
    require(reference['build']['revision'] == '9484e00b731815533b0014c5db8615865cafa8c0', 'PARSEC revision')
    native = index(reference['results'], ['case', 'variant', 'pipeline_threads'], 'PARSEC reference')
    a = index(port['A'], ['case', 'mode'], 'Dedup A')
    b = index(port['B'], ['case', 'mode', 'cuts', 'workers'], 'Dedup B')
    cases = ('test', 'simdev', 'zeros', 'mixed', 'unique', 'aligned')
    require((len(native), len(a), len(b)) == (24, 12, 48), 'Dedup matrix')
    archives = 0
    for case in cases:
        for cuts, width in [('serial', 1), ('pthreads', 5), ('pthreads', 8)]:
            base = native[case, cuts, width]
            require(base['track'] == 'B' and base['upstream_decode'], case)
            for mode in ('cs', 'cil'):
                for workers in (1, 2):
                    row = b[case, mode, cuts, workers]
                    require(row['track'] == 'B' and row['native_exact'] and row['verified']
                            and row['samples'], case)
                    for key in ('input_sha256', 'output_sha256', 'decisions_sha256', 'chunks',
                                'input_bytes', 'output_bytes', 'duplicates'):
                        require(row[key] == base[key], (case, mode, cuts, key))
                    require(row['unique'] == row['compressions'] == base['literals'] and
                            all(x['skipped_deflate'] == row['duplicates'] for x in row['samples']), case)
                    # Both pthread pool sizes must agree. Count each port archive once.
                    if width != 8:
                        archives += len(row['samples'])
        for mode in ('cs', 'cil'):
            row = a[case, mode]
            base = native[case, 'kernel', 1]
            require(row['track'] == base['track'] == 'A' and row['cuts'] == 'serial' and
                    row['input_sha256'] == native[case, 'serial', 1]['input_sha256'] and
                    row['compressions'] == 0 and row['unique'] == base['literals'] and
                    all(row[k] == base[k] for k in ('decisions_sha256', 'chunks', 'duplicates')), case)
    return dict(cases=len(cases), checkedPortArchives=archives,
                differingCutPolicies=[case for case in cases if native[case, 'serial', 1]['decisions_sha256']
                                      != native[case, 'pthreads', 5]['decisions_sha256']])


def files(reference, port):
    require(port['hash'] == 'SHA256' and port['reference'] == reference['build']['revision']
            == 'a74f90d293e05856d19a4c0ac2b29b46ef16cf23', 'fclones revision and algorithm')
    inputs = index(reference['datasets'], ['scale'], 'fixture')
    require(set(inputs) == {(s,) for s in ('small', 'mixed', 'medium')}, 'fixture matrix')
    checked = {}
    for (name,), base in inputs.items():
        data = port['datasets'][name]
        require(base['all_checks_passed'] and base['groups_sha256'] == data['reportSha256']
                and base['manifest_sha256'] == data['manifestSha256'] and
                base['input_bytes'] == data['bytes'] and base['files'] == data['files'], name)
        probe = base['probe']
        model = base['model']
        for variants in data['profiles'].values():
            if not variants or variants[0]['work']['threshold'] != probe['suffix_threshold']:
                continue
            shapes = set()
            for row in variants:
                work = row['work']
                shapes.add((work['engine'], work['workers'], work['schedule']))
                require(work['threshold'] == probe['suffix_threshold'] and
                        work['prefixFiles'] == probe['prefix_hashes'] and
                        work['suffixFiles'] == probe['suffix_hashes'] and
                        work['fullBytes'] == probe['full_hash_bytes'] and
                        work['fullFiles'] == model['full_hashes'] and
                        work['prefixBytes'] + work['suffixBytes'] + work['fullBytes'] == model['logical_hash_bytes']
                        and work['groups'] == base['stats']['group_count']
                        and work['reportedPaths'] == base['stats']['total_file_count'], (name, 'stages'))
            expected = {('cil', 1, 'groups'), ('cil', 2, 'files'), ('cil', 2, 'groups'),
                        ('host', 1, 'groups'), ('host', 2, 'groups')}
            require(shapes == expected and len(variants) == len(expected), (name, 'variants'))
            checked[name] = dict(groups=base['stats']['group_count'], threshold=probe['suffix_threshold'],
                                 stages=model, digest=base['groups_sha256'])
        require(name in checked, (name, 'device threshold'))
    return checked


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ('dedup_reference', 'dedup_port', 'files_reference', 'files_port'):
        parser.add_argument(key, type=Path)
    args = vars(parser.parse_args())
    raw = {k: p.read_bytes() for k, p in args.items()}
    results = {k: json.loads(v) for k, v in raw.items()}
    try:
        report = dict(dedup=dedup(results['dedup_reference'], results['dedup_port']),
                      files=files(results['files_reference'], results['files_port']),
                      sha256={k: hashlib.sha256(v).hexdigest() for k, v in raw.items()})
    except (KeyError, ValueError, TypeError) as error:
        parser.error(str(error))
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
