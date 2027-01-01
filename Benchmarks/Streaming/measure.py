"""Compare prebuilt serial and bounded hosts. Optional replay uses generated public fixtures."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import statistics
import struct
import subprocess


def check(ok, description):
    if not ok:
        raise ValueError(description)


def audit(folder, name, cuts):
    raw = folder / (name + ".dat")
    trace = folder / (cuts + "-" + name + ".trace")
    decisions = trace.read_bytes()
    seen = set()
    with raw.open("rb") as stream:
        for length, literal, key in struct.iter_unpack("<QB20s", decisions):
            check(0 < length <= 8 * 1024**2, "invalid trace length")
            block = stream.read(length)
            check(len(block) == length and hashlib.sha1(block).digest() == key, "invalid trace key")
            check(literal == int(key not in seen), "incorrect first-use decision")
            seen.add(key)
        check(not stream.read(1), "trailing input")
    return [str(raw), str(trace)], dict(rawSha256=hashlib.sha256(raw.read_bytes()).hexdigest(),
        decisions=hashlib.sha256(decisions).hexdigest(), hashes=len(decisions) // 29, literals=len(seen))


def suite(folder):
    if folder:
        for cuts in ("serial", "pthreads"):
            for name in ("mixed", "unique", "zeros"):
                paths, expected = audit(folder, name, cuts)
                yield "A", cuts + "-" + name, ["--replay", *paths], expected
    yield "B", "generated-v1", [], dict(hashes=1024, literals=768,
        decisions="d8250649904e8d7eb4eff90ec3429f6a441b8d8f43c1aa4b99096feaf17cc931")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--traces", type=Path)
    args = parser.parse_args()
    app = Path(__file__).resolve().parents[2] / "tmp/streaming/app/Streaming.dll"
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="2")
    command = ["dotnet", str(app)]
    tests = subprocess.check_output(command + ["--test"], text=True, env=env, timeout=45)
    runs = []
    for track, name, inputs, expected in suite(args.traces):
        variants = {}
        payload = None
        for variant, options in (("serial", ["--serial"]), ("one", ["--workers", "1"]), ("two", ["--workers", "2"])):
            result = json.loads(subprocess.check_output(command + inputs + options + ["--samples", "7"],
                env=env, timeout=120))
            counts = result["metrics"]
            check(result["ok"] and result["decisionSha256"] == expected["decisions"], "decision mismatch")
            check(counts["hashes"] == expected["hashes"] and counts["compressions"] == expected["literals"],
                  "work mismatch")
            payload = payload or result["payloadSha256"]
            check(payload == result["payloadSha256"], "payload mismatch")
            result["medianMs"] = statistics.median(result["samplesMs"])
            variants[variant] = result
        runs.append(dict(track=track, name=name, expected=expected, variants=variants))
    print(json.dumps(dict(scope="exploratory host C# only, no segmentation or archive",
        sdk=subprocess.check_output(["dotnet", "--version"], text=True).strip(),
        dllSha256=hashlib.sha256(app.read_bytes()).hexdigest(), checks=tests.strip(), runs=runs), indent=2))


if __name__ == "__main__":
    main()
