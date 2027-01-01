# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check published Bitset.gv or Scale.gv applications after relocation."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
import subprocess
from tempfile import TemporaryDirectory


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("example", choices=["bitset", "scale"])
    parser.add_argument("jit", type=Path)
    parser.add_argument("aot", type=Path)
    args = parser.parse_args()
    manifest = (args.jit / "api.json").read_bytes()
    assert manifest == (args.aot / "api.json").read_bytes()
    api = json.loads(manifest)
    assert api["schema"] == "give.array-cil.v1"
    assert api["inputs"] == (4 if args.example == "bitset" else 1)
    assert api["assemblySha256"] == hashlib.sha256((args.jit / "GiveArrays.dll").read_bytes()).hexdigest()
    assert not (args.aot / "GiveArrays.dll").exists()
    assert not (args.aot / "GiveArraysApp.dll").exists()
    executables = [["dotnet", str(args.jit.resolve() / "GiveArraysApp.dll")],
                   [str(args.aot.resolve() / ("GiveArraysApp.exe" if os.name == "nt" else "GiveArraysApp"))]]
    rng = random.Random(142)
    checks = 0
    with TemporaryDirectory(prefix="give-array-check-") as scratch:
        root = Path(scratch)

        def check(inputs, expected, measure=False):
            nonlocal checks
            paths = []
            for n, data in enumerate(inputs):
                path = root / f"buffer {n}.bin"
                path.write_bytes(data)
                paths.append(path)
            for exe in executables:
                command = exe + (["--measure"] if measure else []) + paths
                out = subprocess.check_output(command, text=True, timeout=15, cwd=root)
                rows = out.splitlines()
                assert len(rows) == (5 if measure else 1), out
                for row in rows:
                    fields = list(map(int, row.split(",")))
                    assert tuple(fields[:2]) == expected, (exe, list(map(len, inputs)), expected, row)
                    assert len(fields) == (4 if measure else 2) and all(x >= 0 for x in fields[2:])
                    checks += 1

        if args.example == "bitset":
            for words in [0, 1, 7, *range(8, 17), 127, 131066]:
                buffers = [rng.randbytes(words * 8), rng.randbytes(words * 8),
                           rng.randbytes(72), rng.randbytes(72)]
                a, b, c, d = (int.from_bytes(x, "little") for x in buffers)
                check(buffers, (0, (a & b).bit_count() + (c & d).bit_count()), words == 127)
            ones = b"\xff" * (131066 * 8)
            check([ones] * 4, (0, len(ones) * 16))
            over = bytes(131067 * 8)
            check([over, over, b"", b"x"], (5, 0))
            check([b"", b"x", over, over], (4, 0))
            check([ones, ones, b"x", b"x"], (4, 0), True)
            check([b""], (5, 0))
        else:
            for n in [0, 15, 16, 63, *range(64, 81), 262133]:
                data = rng.randbytes(n)
                check([data], (0, 2 * sum(data)), n == 262133)
            check([bytes(262134)], (5, 0))

        for exe in executables:
            too_large = root / "too-large.bin"
            too_large.write_bytes(bytes(1048577))
            for files in [[], ["missing.bin"], [too_large]]:
                result = subprocess.run(exe + files, cwd=root, capture_output=True, timeout=15)
                assert result.returncode == 2 and not result.stdout and result.stderr, result
    print(f"PASS {args.example}, {checks} result rows and 6 input refusals, plan {api['planSha256']}")


if __name__ == "__main__":
    main()
