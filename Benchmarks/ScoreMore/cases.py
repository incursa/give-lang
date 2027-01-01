"""Reference controls and validation for regular files and dense integer records."""
import importlib.util
import json
import re
import sys

from lab import HERE, TMP, WORK, require, save, sha, specs, timing

sys.path.insert(0, str(HERE.parent / "FclonesReference"))
import run as files

module = importlib.util.spec_from_file_location("native_dense", HERE.parent / "Native/run.py")
native = importlib.util.module_from_spec(module)
module.loader.exec_module(native)

PINNED_FILES = {
    "fclones": "2dd39da5e94e1dd1d108be229837db763d7025c757d62dfc2da5b92c1e3d4df0",
}
SCALES = ("small", "mixed", "medium")


def dense():
    folder = WORK / "dense"
    data = folder / "records.bin"
    digest = sha(data)
    require(digest == "422d06f2c2049d6fd9c388aa8e7f5cd7b4c79368b6b42a92e40cc4e1bcac34d4", "dense input drift")
    expected = dict(rows=65536, digest=4105621761)
    spec = specs("Dense", "dense-65536", "Dense", "Native C++", [data],
                 [folder / "native", "batch", "cpp", data],
                 dict(**expected, bytes=data.stat().st_size, rounds_per_row=16, seed=152026), digest,
                 "Local direct C++ control, not an external suite. Same little-endian records, wrapping arithmetic and ordered digest. Includes startup and file I/O.",
                 355)

    def validate(arm, result):
        require(not result["stderr"] and json.loads(result["stdout"]) == expected, "dense digest mismatch")
    return spec, validate


def check_files():
    info = json.loads((files.WORK / "build.json").read_bytes())
    require(info["revision"] == files.REVISION and info["archive_sha256"] == files.ARCHIVE
            and info["binaries"]["fclones"] == PINNED_FILES["fclones"], "fclones cache provenance")
    for name, expected in PINNED_FILES.items():
        require(sha(files.WORK / "target/release" / name) == expected, "changed reference " + name)


def discovery(scale, prepare=False):
    check_files()
    folder = WORK / scale
    probe_file = WORK / (scale + "-probe.json")
    if prepare:
        files.generate(folder, scale)
        with timing():
            report, log, _ = files.invoke(files.command(folder, "B-sha256", 1))
        save(probe_file, dict(report=report, log=log))
    probe = json.loads(probe_file.read_bytes())
    groups, manifest = files.inspect(folder)
    blocks = files.SCALES[scale]
    require(len(manifest) == blocks * 60, "wrong fixture size")
    files.check(folder, probe["report"], groups, manifest, True)
    # Only the stock CLI is pinned here. Its redundant-path counts distinguish
    # the two supported suffix policies on this exact fixture.
    observed = files.stages(probe["log"])
    reduction = observed["prefix"] - observed["suffix"]
    require(reduction in (0, blocks), "unrecognized suffix pruning")
    threshold = 65536 if reduction else 67108864
    work = files.work_model(manifest, threshold, blocks)
    redundant = work["prefix_hashes"] - 11
    prefix = 12 * blocks - 1
    stages = dict(selected=work["selected_files"], size=redundant, paths=redundant, prefix=prefix,
                  suffix=prefix - work["suffix_hashes"] // 8)
    require(files.stages(probe["log"]) == stages, "reference stages")
    work.update(files=len(manifest), input_bytes=sum(x[1] for x in manifest),
                suffix_threshold=threshold, groups=len(groups), groups_sha256=files.digest(groups))
    spec = specs("fclones", scale, "Files", "Native Rust", [folder, threshold],
                 files.command(folder, "B-sha256", 1), work, files.digest(manifest),
                 "fclones 0.35.0 SHA-256 CLI. Width one per Rust pool, not a single OS thread. Give rules drive host file reads and hashing. Reports differ in metadata. Native byte counts modeled from verified pruning.",
                 360 + blocks)

    def validate(arm, result):
        doc = json.loads(result["stdout"])
        log = result["stderr"]
        if arm == "ref":
            files.check(folder, doc, groups, manifest, True)
            require(not re.search(r"\b(warn|error):", log, re.I) and files.stages(log) == stages,
                    "fclones native stages")
        else:
            require(not log and doc["groups"] == groups, "duplicate path mismatch")
            for k in ("selected_files", "prefix_hashes", "suffix_hashes", "full_hashes",
                      "full_hash_bytes", "logical_hash_bytes"):
                require(type(doc[k]) is int and doc[k] == work[k], "managed discovery mismatch " + k)
    return spec, validate
