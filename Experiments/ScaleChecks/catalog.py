# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build one catalog per tier. Verify each route against the independent tariff oracle."""
import argparse
import hashlib
import json
import os
import runpy
import struct
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
ports = runpy.run_path(str(ROOT / "Experiments/LanguageBreadth/large_ports.py"))
generator = runpy.run_path(str(ROOT / "Benchmarks/Preview/Project/generate.py"))


def read_catalog(path):
    with path.open("rb") as stream:
        if stream.readline(32) != b"give.catalog.v1\n":
            raise ValueError("catalog tag")
        count, = struct.unpack("<i", stream.read(4))
        for _ in range(count):
            size, = struct.unpack("<i", stream.read(4))
            if size <= 0:
                raise ValueError("segment size")
            digest, payload = stream.read(32), stream.read(size)
            if digest != hashlib.sha256(payload).digest():
                raise ValueError("segment hash")
            yield json.loads(payload)
        if stream.read(1):
            raise ValueError("extra data")


def tier(folder, lines, paths):
    zones = range(lines // 4000)
    catalog = folder / "routes.gvc"
    env = dict(os.environ, DOTNET_GCHeapHardLimit="100000000")
    with catalog.open("wb") as output:
        subprocess.run(["dotnet", ports["LIB"], "package", "--catalog", "--units", str(len(paths)),
                        "--source-bytes", str(16 << 20), "--declarations", str(33 * len(zones)), *paths],
                       cwd=folder, stdout=output, timeout=300, env=env, check=True)
    bodies = slots = largest = calls = routes = segments = 0
    for segment in read_catalog(catalog):
        segments += 1
        routes += len(segment["exports"])
        for body in segment["bodies"]:
            steps = body["exports"][0]["plan"]["steps"]
            bodies += 1
            calls += sum(s["activity"]["name"].startswith("call.") for s in steps)
            slots += len(steps)
            largest = max(largest, len(steps))
    if routes != len(zones)*4 or bodies != len(zones)*32 or segments != len(zones):
        raise ValueError((routes, bodies, segments))
    data, expected = ports["requests"](zones)
    for flags in ([], ["--checked"]):
        result = subprocess.run(["dotnet", ports["HOST"], "--serve", catalog, "--catalog", *flags],
                                input=data, stdout=subprocess.PIPE, env=env, timeout=300, check=True)
        ports["verify"](result.stdout, expected)
    print(json.dumps(dict(lines=lines, files=len(paths), sourceBytes=sum(p.stat().st_size for p in paths),
                          declarations=len(zones)*33, routes=routes, segments=segments, bodies=bodies, calls=calls,
                          slots=slots, largest=largest, catalogBytes=catalog.stat().st_size,
                          repliesPerMode=len(expected))), flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--through", type=int, choices=ports["TIERS"], default=100000)
    args = parser.parse_args()
    with TemporaryDirectory() as directory:
        folder = Path(directory)
        paths = []
        lines = 0
        for zone in range(args.through // 4000):
            for part in ("schedule", "entries"):
                path = folder / f"{part}{zone}.gv"
                source = "\n".join(generator[part](zone)) + "\n"
                lines += source.count("\n")
                path.write_text(source)
                paths.append(path)
            if lines != 4000*(zone+1):
                raise ValueError("source generator changed")
            if lines in ports["TIERS"]:
                tier(folder, lines, paths)
