# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Black-box module export, consumer binding and pin checks using the Release CLI."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile


def pin(data):
    return hashlib.sha256(data).hexdigest()


def main():
    compiler = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix="give modules ") as work:
        root = Path(work)

        def project(name, source, legacy=False):
            (root / name).write_text(source, encoding="utf8")
            manifest = {"schema": "give.project.v3", "source": name}
            if legacy:
                manifest.update(schema="give.project.v2", profile="records")
            (root / (name + ".json")).write_text(json.dumps(manifest), encoding="utf8")
            return name

        attempts = 0

        def invoke(*args, error=None):
            nonlocal attempts
            result = subprocess.run(["dotnet", compiler, *args], capture_output=True,
                                    timeout=20, cwd=root, check=False)
            attempts += 1
            if error is None:
                if result.returncode or not result.stdout:
                    raise AssertionError((args, result.returncode, result.stderr))
            elif result.returncode != 1 or result.stdout or error.lower().encode() not in result.stderr.lower():
                raise AssertionError((args, result.returncode, result.stdout[:160], result.stderr))
            return result.stdout

        src = project("Amounts.gv", """interface Money { long units; }
record Dollars implements Money { long units; }
Dollars New(int n) { return Dollars(n); }
long Get(Money m) { return m.units; }
""")
        data = invoke("pack", "Amounts", src)
        if data != invoke("pack", "Amounts", src + ".json"):
            raise AssertionError("Nondeterministic module")
        package = root / "module.json"
        package.write_bytes(data)
        digest = pin(data)
        consumer = project("Use.gv", "long main(){return Get(New(42));}")
        output = json.loads(invoke("link", package, digest, consumer))
        if output["schema"] != "give.scalar.v1":
            raise AssertionError("Expected a closed scalar result")
        invoke("link", package, pin(b"stale"), consumer, error="SHA-256")
        invoke("link", package, digest, project("Other.gv", """
record Hash { long units; }
long main(){return Get(Hash(42));}
"""), error="Other.gv(3,")
        invoke("link", package, digest, project("Broken.gv", "long main(){return"), error="Broken.gv")
        invoke("pack", "Amounts", consumer, error="GV2010")
        invoke("pack", "Amounts", project("Bad.gv", "long Bad(){return Missing();}"), error="Bad.gv")
        invoke("pack", "Amounts", project("Old.gv", "", legacy=True), error="give.project.v3")

        for field, value in [("kind", "shape"), ("requires", ["Test"]), ("extends", "Other")]:
            forged = json.loads(data)
            forged["types"][0][field] = value
            variant = json.dumps(forged).encode()
            package.write_bytes(variant)
            invoke("link", package, pin(variant), consumer, error="metadata")
        for variant in [b'{"schema":"give.module.v1",' + data[1:], b"\xff", b"0" * (4 * 1048576 + 1)]:
            package.write_bytes(variant)
            invoke("link", package, pin(variant), consumer, error="module")
        parts = [project("Value.gv", "namespace Math; public record Value { int n; }"),
                 project("Read.gv", "namespace Math; public int AsInt(Value v) {return v.n;}")]
        invoke("project-check", "--pack", "Math", *parts)
        invoke("project-check", "--pack", "Math", parts[1], error="Value")
        module = invoke("pack", "Math", *parts)
        package.write_bytes(module)
        caller = project("Call.gv", """namespace App; import Math;
public int main(int a, int b) {return AsInt(Value(a + b));}""")
        invoke("project-check", caller, error="--link")
        invoke("project-check", "--link", package, pin(module), caller)
        invoke("project-check", "--link", package, pin(b""), caller, error="pin")
        invoke("link", package, pin(module), caller, error="GV3000")
        invoke("project-check", "--package", "--module", package, pin(module), caller)
        invoke("project-check", "--package", "--module", package, pin(b""), caller, error="pin")
        print(f"PASS {attempts} Give module invocations")


if __name__ == "__main__":
    main()
