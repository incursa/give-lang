# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare one legacy Give project snapshot against v3 without changing the checkout."""
import argparse
import hashlib
import json
from pathlib import Path
import stat
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
COMPILER = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
V3 = "give.project.v3"
PROFILES = {
    "give.project.v1": {"integer", "text", "data", "records", "segments"},
    "give.project.v2": {"records", "segments"},
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def snapshot(path, limit):
    if not stat.S_ISREG(path.lstat().st_mode):
        raise ValueError("Expected a regular file without a symbolic link.")
    with path.open("rb") as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError(f"File exceeds {limit} bytes.")
    data.decode("utf-8-sig", errors="strict")
    return data


def unique(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate JSON field.")
    return result


def load(path):
    requested = path.name if path.name.endswith((".gv", ".give")) else None
    manifest = path.with_name(path.name + ".json") if requested else path
    if not manifest.name.endswith((".gv.json", ".give.json")):
        raise ValueError("Expected a legacy .gv or .gv.json path.")
    raw = snapshot(manifest, 16384)
    header = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique)
    if (not isinstance(header, dict) or set(header) != {"schema", "source", "profile"} or
            not all(isinstance(v, str) for v in header.values()) or
            header["profile"] not in PROFILES.get(header["schema"], set())):
        raise ValueError("Expected a supported give.project.v1 or give.project.v2 manifest.")
    name = header["source"]
    if (not name.endswith((".gv", ".give")) or not name.rsplit(".", 1)[0] or
            any(c in "/\\:" or ord(c) < 32 or 127 <= ord(c) <= 159 for c in name) or
            (requested and requested != name)):
        raise ValueError("Expected a matching sibling source filename.")
    name.encode("utf-8", errors="strict")
    return header, raw, snapshot(manifest.with_name(name), 1 << 20)


def arithmetic(plan):
    """Describe stage modes, including defaults from the old wire formats."""
    schema = plan["schema"]
    if schema == "monad.pipeline.v1":
        return (["filter:wrap-i32"] if plan["filter"] is not None else []) + ["map:wrap-i32"]
    modes = []
    if schema.startswith("give.segments.") and plan["predicate"] is not None:
        modes.append("predicate:" + plan.get("predicateArithmetic", "wrap-i32"))
    for stage in plan.get("stages", []):
        mode = "wrap-i32" if schema == "monad.pipeline.v2" else stage["arithmetic"]
        modes.append(stage["kind"] + ":" + mode)
    return modes


def compile_plan(compiler, directory, manifest, name, source):
    directory.mkdir()
    (directory / name).write_bytes(source)
    project = directory / "Snapshot.gv.json"
    project.write_bytes(manifest)

    def invoke(action):
        result = subprocess.run(["dotnet", compiler, action, project], timeout=30, capture_output=True)
        if (result.returncode not in (0, 1) or (result.returncode and
                (result.stdout or not result.stderr)) or (not result.returncode and not result.stdout)):
            raise RuntimeError(f"Unexpected compiler response to {action} ({result.returncode}).")
        return result

    attempt = invoke("project-plan")
    if attempt.returncode:
        check = invoke("project-check")
        message = attempt.stderr.decode("utf-8", errors="replace").splitlines()[0]
        return None, {"accepted": check.returncode == 0, "diagnostic": message[:512]}

    raw = attempt.stdout
    plan = json.loads(raw, object_pairs_hook=unique)
    return raw, {"accepted": True, "planSchema": plan["schema"], "sha256": sha(raw),
                 "stageModes": arithmetic(plan)}


def compare(path, compiler=COMPILER):
    if not compiler.is_file():
        raise ValueError(f"Build the Release compiler first. Missing {compiler}")
    header, raw, source = load(path)
    name = header["source"]
    candidate = json.dumps({"schema": V3, "source": name}, ensure_ascii=False).encode()
    with tempfile.TemporaryDirectory(prefix="give migration ") as work:
        before, legacy = compile_plan(compiler, Path(work) / "legacy", raw, name, source)
        after, give = compile_plan(compiler, Path(work) / "give", candidate, name, source)

    # Never grant equivalence for two missing plans, successful binding alone,
    # a sample result, or even an equal digest without comparing the bytes.
    if not legacy["accepted"]:
        status, reason = "invalid", "Legacy compilation failed."
    elif before is None or after is None:
        diagnostic = give.get("diagnostic", "")
        effect = "MS5200:" in diagnostic or ("MS5106:" in diagnostic and
                  any(f"helper '{op}'" in diagnostic for op in ("read", "write")))
        status = "unsupported"
        reason = ("Host effect needs review." if effect else
                  "Legacy profile has no comparable plan." if before is None else
                  "Give v3 could not emit a plan.")
    elif before == after:
        known = {"records": {"monad.pipeline.v1", "monad.pipeline.v2", "monad.pipeline.v3"},
                 "segments": {"give.segments.v1", "give.segments.v2"}}
        if legacy["planSchema"] in known.get(header["profile"], set()):
            status, reason = "equivalent", "Exact project-plan bytes."
        else:
            status, reason = "unsupported", "Review this plan format."
    else:
        status, reason = "changed", "Plan bytes differ."
        if legacy["stageModes"] != give["stageModes"]:
            reason = "Stage order or arithmetic differs."
    return {"status": status, "reason": reason, "source": name, "sourceSha256": sha(source),
            "manifestSha256": sha(raw), "schema": header["schema"], "profile": header["profile"],
            "legacy": legacy, "give": give}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("projects", nargs="+", type=Path)
    parser.add_argument("--compiler", type=Path, default=COMPILER)
    args = parser.parse_args()
    rows = []
    code = 0
    for path in args.projects:
        try:
            row = compare(path, args.compiler)
        except (ValueError, OSError, RuntimeError, KeyError, TypeError, RecursionError,
                subprocess.TimeoutExpired) as error:
            row = {"status": "error", "reason": str(error)[:512]}
        rows.append({"project": str(path), **row})
        if row["status"] in {"invalid", "error"}:
            code = 2
        elif row["status"] != "equivalent":
            code = max(code, 1)
    print(json.dumps({"schema": "give.migration.v1", "projects": rows}, indent=2))
    return code


if __name__ == "__main__":
    raise SystemExit(main())
