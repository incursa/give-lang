#!/usr/bin/env python3
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check tracked Give implementation headers, notices and reviewed dependency terms."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
import tomllib

ROOT = Path(__file__).resolve().parents[1]
COPYRIGHT = "SPDX-FileCopyrightText: Samuel McAravey"
LICENSE = "SPDX-License-Identifier: Apache-2.0"
BOOKLET_IMAGE = "5265c778588e6721f258b4202f4a06e06cc66ecd51cc4c646acc2eed03110f4c"
# Compare canonical text, including all copyright and permission notices.
# Review changes to these files separately from routine package builds.
PINNED = {
    "LICENSE": "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30",
    "NOTICE": "1b0736e9b4f6b4472a36f30e69e3e3b94c201e6f5d36b21f3ff0fa16ce727205",
    "Benchmarks/Fclones/LICENSE.fclones": "fa876876689ee8c7ad01e3d332f53502bece80de772d4239dced8f3398014000",
    "examples/bitset/LICENSE-Anomaly.txt": "a58ea346eb30077da23dec14fd73f84929b4136a41dd61c78c89f2ea66a52cc8",
    "Experiments/ConsolePortable/Unicode-LICENSE.txt": "68af68845f9302fdc7f4d903cbdb6f1d376cd97e9c753bff087c35917e7d8831",
    "Experiments/Editor/client/icon.png": "285afd328504cf349935ac7f2f42956dde3c087e1736058356df9b1d19d71b11",
    f"Experiments/PlaygroundPackage/Booklet/{BOOKLET_IMAGE}/GiveNumeric.wasm": BOOKLET_IMAGE,
    "CONTRIBUTOR-AGREEMENT.md": "a7ee3d9da7d6351c15ee47a75f0a4c3f8dd28f8b0980e985d10cf99533e27637",
}
AGREEMENT = "incursa-give-contributor-agreement-v1"
MIXED = {
    "examples/bitset/Bitsets.gv": ("2026 Anomaly", "MIT"),
    "Experiments/TypesBcl/Characters/ClassRanges.gv": ("2016-2025 Unicode, Inc.", "Unicode-3.0"),
    "Experiments/SelfHosting/WasmCompiler/Wasm.gv": ("2016-2025 Unicode, Inc.", "Unicode-3.0"),
}
SHELL = {".py", ".sh", ".ps1", ".command", ".yml", ".yaml", ".jq", ".ninja"}
SLASH = {".cs", ".csx", ".fs", ".fsx", ".c", ".h", ".cc", ".cpp", ".rs", ".m",
         ".swift", ".js", ".cjs", ".mjs", ".ts", ".mts", ".tsx", ".jsx"}
LAUNCHERS = {"give", "Experiments/MetalHost/device", "Experiments/LanguageLab/lab"}
ANNOTATED = {".gv", ".give", ".msf", ".gvx", ".gasm", ".gvs", ".gv.in",
             ".csproj", ".fsproj", ".props", ".targets", ".html", ".css",
             ".cs.in", ".mjs.in", ".csproj.in", ".proj.in", ".cs.txt", ".gv.txt",
             ".gv.json.in", ".html.in", ".command.in", ".gmb", ".glt", ".wat", ".smt2"}
UNICODE_DATA = "Experiments/ConsolePortable/unicode17.json"


def tracked():
    output = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT)
    return set(output.decode("utf-8").rstrip("\0").split("\0"))


def marker(path):
    suffix = Path(path).suffix.lower()
    if suffix in SHELL or path in LAUNCHERS:
        return "#"
    if suffix in SLASH:
        return "//"
    return None


def header(prefix):
    return f"{prefix} {COPYRIGHT}\n{prefix} {LICENSE}\n".encode()


def start(data):
    # Leave interpreter selection and .NET file-based app directives first.
    offset = 0
    if data.startswith(b"#!"):
        offset = data.index(b"\n") + 1
    while data.startswith(b"#:", offset):
        offset = data.index(b"\n", offset) + 1
    return offset


def metadata(files):
    """Only allow explicit files or the documented extension groups."""
    annotations = tomllib.loads((ROOT / "REUSE.toml").read_text("utf-8"))["annotations"]
    covered = set()
    for group in annotations:
        paths = group["path"]
        paths = [paths] if isinstance(paths, str) else paths
        for path in paths:
            if path == UNICODE_DATA:
                if group["SPDX-License-Identifier"] != "Unicode-3.0" or "Unicode, Inc." not in group["SPDX-FileCopyrightText"]:
                    raise ValueError("Preserve the Unicode data attribution")
            elif (group["SPDX-License-Identifier"] != "Apache-2.0" or
                  group["SPDX-FileCopyrightText"] != "Samuel McAravey"):
                raise ValueError(f"Review the source attribution for {path}")
            if path.startswith("Benchmarks/**.") or (path.startswith("**") and path[2:] in ANNOTATED):
                prefix, suffix = path.split("**")
                covered.update(f for f in files if f.startswith(prefix) and f.endswith(suffix))
            elif path in files:
                covered.add(path)
            else:
                raise ValueError(f"Stale or unsupported license annotation: {path}")
    if UNICODE_DATA not in covered:
        raise ValueError("Missing Unicode data attribution")
    return covered


def check(files):
    required = {"CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "SECURITY.md", "docs/third-party.md",
                ".github/workflows/contributor-agreement.yml", ".github/workflows/licensing.yml",
                "Experiments/Editor/client/package-lock.json", "REUSE.toml"}
    for path in sorted(required | PINNED.keys()):
        if path not in files or not (ROOT / path).is_file() or not (ROOT / path).stat().st_size:
            raise ValueError(f"Missing required file {path}")
    for path, digest in PINNED.items():
        if sha256((ROOT / path).read_bytes()).hexdigest() != digest:
            yield f"{path}: file differs from its approved digest. Review the terms and provenance."
    workflow = (ROOT / ".github/workflows/contributor-agreement.yml").read_text("utf-8")
    for setting in (f"agreement-id: {AGREEMENT}", f"storage-path: signatures/{AGREEMENT}.json",
                    "status-context: Contributor Agreement",
                    "fail-on-unlinked-commit-author: 'true'"):
        if setting not in {line.strip() for line in workflow.splitlines()}:
            yield f"Agreement terms and signature store must agree. Expected {setting}"
    guide = (ROOT / "CONTRIBUTING.md").read_text("utf-8")
    for setting in ("signature-comment", "recheck-comment"):
        values = [line.strip().removeprefix(setting + ": ") for line in workflow.splitlines()
                  if line.strip().startswith(setting + ": ")]
        if (len(values) != 1 or not values[0] or values[0] not in guide or
                f"github.event.comment.body == '{values[0]}'" not in workflow):
            yield f"Keep {setting} in sync with the event filter and CONTRIBUTING.md"
    for path, (owner, terms) in MIXED.items():
        sidecar = path + ".license"
        expected = [COPYRIGHT, "SPDX-FileCopyrightText: " + owner, LICENSE + " AND " + terms]
        if path not in files or sidecar not in files or (ROOT / sidecar).read_text("utf-8").splitlines() != expected:
            yield f"{sidecar}: preserve both the original and upstream attributions"

    covered = metadata(files)
    for path in sorted(files):
        if path.endswith("package-lock.json"):
            packages = json.loads((ROOT / path).read_bytes())["packages"]
            for name, package in packages.items():
                if name and package.get("license") not in {"MIT", "ISC", "Apache-2.0"}:
                    yield f"{path}: review missing or unexpected dependency license for {name}"
        if path.lower().endswith(".wasm") and (path not in covered or path not in PINNED):
            yield f"{path}: review the WebAssembly source and record the binary's attribution and digest"
        if path in covered:
            continue
        prefix = marker(path)
        if prefix:
            data = (ROOT / path).read_bytes()
            if not data.startswith(header(prefix), start(data)):
                yield f"{path}: missing Give SPDX header. See CONTRIBUTING.md"
        elif path.lower().endswith(tuple(ANNOTATED)):
            yield f"{path}: missing source annotation in REUSE.toml"


if __name__ == "__main__":
    files = tracked()
    errors = list(check(files))
    if errors:
        print("\n".join(errors[:30]), file=sys.stderr)
        sys.exit(f"Failed {len(errors)} licensing checks.")
    print(f"PASS license and notice checks across {len(files)} tracked files")
