# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check complete output and admission boundaries in the prepared directory."""
from pathlib import Path
import hashlib
import json
import os
import subprocess
import tempfile

inputs = sorted(Path("input").glob("*"))
expected = Path("expected.bin").read_bytes()
env = dict(os.environ, DOTNET_TieredCompilation="0")
env.pop("DOTNET_PROCESSOR_COUNT", None)
api = json.loads(Path("jit/api.json").read_text())
assert api["planSha256"] == hashlib.sha256(Path("Batch.json").read_bytes()).hexdigest()
assert api["assemblySha256"] == hashlib.sha256(Path("jit/GiveBatch.dll").read_bytes()).hexdigest()
split = api.get("partition")
if split:
    assert len(inputs) == api["inputs"] == 1 and api["independentPages"] == 0
    assert api["storage"]["serialFusion"] and api["storage"]["seedUsesEncodedLength"]
    assert split["kind"] == "row-range" and split["failureOrder"] == "row"
else:
    assert api["inputs"] == api["independentPages"] == len(inputs) == 16


def run(command, limit, output, pages, ok=True):
    p = subprocess.run([*command, str(limit), output, *pages], capture_output=True, text=True,
                       env=env, timeout=30)
    assert p.returncode == (0 if ok else 1), (p.returncode,p.stdout,p.stderr)
    return p.stdout.strip()


for name, command in (("jit", ["dotnet", "jit/GiveBatch.dll"]), ("aot", ["./aot/GiveBatch"])):
    for limit in [1, 2, 0]:
        with tempfile.TemporaryDirectory(dir=".") as folder:
            assert run(command,limit,folder,inputs) == "4667030636082247010"
            wire = b"".join((Path(folder)/str(i)).read_bytes() for i in range(len(inputs)))
            assert wire == expected
            print(name,limit,len(wire),hashlib.sha256(wire).hexdigest())
            if split:
                assert run(command,limit,"--checksum",inputs) == "4667030636082247010"
                samples = run(command,limit,"-",inputs).splitlines()
                assert len(samples) == 5
                for line in samples:
                    _, digest, _, _, allocated, *tasks = map(int,line.strip(",").split(","))
                    assert digest == 4667030636082247010 and sum(tasks[3::4]) == len(expected)
                    assert allocated < (128_000 if limit == 1 else 2_250_000), allocated
                print(name,limit,"checksum and allocation bounds PASS")
    with tempfile.TemporaryDirectory(dir=".") as folder:
        src = Path(folder)/"row"
        dst = Path(folder)/"out"
        dst.mkdir()
        src.write_bytes(bytes(25)+bytes([16])+bytes(15))
        assert run(command,0,dst,[src,*inputs[1:]],False) == "Contract"
        assert not list(dst.iterdir())
        if split:
            # The width pass must not surface a later invalid record
            # early. Check late invalid length and the empty stream.
            src.write_bytes(bytes(41 * 4095 + 25) + bytes([255]) + bytes(15))
            for limit in (1, 0):
                assert run(command, limit, "--checksum", [src], False) == "Contract"
                assert run(command, limit, dst, [src], False) == "Contract"
                assert not list(dst.iterdir())
            src.write_bytes(b"")
            empty = (14695981039346656037 * 1099511628211**2) & ((1<<64)-1)
            assert int(run(command, 1, "--checksum", [src])) == empty
            too_many = split["maxInputRows"] + 1
            with src.open("wb") as stream:
                stream.truncate(too_many * api["rowBytes"])
            assert "bound" in run(command,0,dst,[src],False)
            assert not list(dst.iterdir())
        src.write_bytes(bytes(41 * (16 if split else 1)))
        assert run(command,0,dst,[src]*len(inputs)) == "8616635123093265389"
        assert all(f.read_bytes()==bytes(80 if split else 5) for f in dst.iterdir())
        (dst/"0").write_bytes(b"original")
        run(command,0,dst,[src]*len(inputs),False)
        assert (dst/"0").read_bytes()==b"original"
        assert "Worker limit" in run(command,5,dst,[src]*len(inputs),False)
        # Small input must remain on one thread even in automatic mode.
        for line in run(command,0,"-",[src]*len(inputs)).splitlines():
            assert len(set(line.strip(",").split(",")[5::4])) == 1
        if split:
            # This is the same binary as the big batch. Vary its input
            # without telling the scheduler where to cut the row stream.
            for n in (3196,3197,63901,65537,split["maxInputRows"]):
                src.write_bytes(bytes(41*n))
                expected_tasks = (n + split["rowsPerTask"] - 1) // split["rowsPerTask"]
                if 41*n >= api["parallelThresholdBytes"]:
                    expected_tasks = max(4, expected_tasks)
                expected_tasks = min(split["maxTasks"], expected_tasks)
                # Each all-zero row contributes five bytes and one zero value.
                mask = (1 << 64) - 1
                prime = 1099511628211
                state = ((14695981039346656037 ^ (5*n)) * prime) & mask
                state = (state * pow(prime, n, 1 << 64)) & mask
                digest = ((state ^ (5*n)) * prime) & mask
                rows = run(command,0,"-",[src]).splitlines()
                assert len(rows) == 5
                for line in rows:
                    assert int(line.split(",")[1]) == digest
                    parts = line.strip(",").split(",")[5:]
                    assert len(parts) == 4*expected_tasks
                    assert list(map(int,parts[3::4])) == [
                        5*((i+1)*n//expected_tasks - i*n//expected_tasks)
                        for i in range(expected_tasks)]
    print(name, "PASS invalid input, existing file, worker bound and small batch")
