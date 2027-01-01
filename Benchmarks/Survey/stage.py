"""Copy cached public fixtures and tools from a trusted lab tmp directory."""
import argparse
import hashlib
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parents[2]
DEST = ROOT / "tmp"
FILES = (
    "dedup-reference/bin", "dedup-reference/inputs", "dedup-reference/build.json",
    "dedup-reference/roi-build.json", "dedup-reference/LICENSE", "ninja-tool",
    "fclones-reference/build.json", "fclones-reference/target/release/fclones",
    "fclones-reference/target/release/discovery", "rayon-target/release/rust-rayon",
    "bots/2607a695128727a3f6c98754367705443663136d.tar.gz", "dedup-aot-cache",
    "dedup-native-profile/stock", "dedup-native-profile/fetch-one", "taskbench/openmp",
    "taskbench/artifacts/bin/TaskBench/release/libtbbridge.dylib", "rust19/cargo/registry",
    "rust19/rustup/toolchains/1.90.0-aarch64-apple-darwin",
)
RENAMED = {
    "dedup-native-profile/results.json": "survey/profile-manifest.json",
    "taskbench/evidence.json": "survey/task-manifest.json",
    "dedup-aot-cache": "native-aot-packages",
}
PINS = {
    "rayon-target/release/rust-rayon": "3e63421616f36f8cb8d9ee1cdca33429a424693f10253b4b5803fa8e8a9459cd",
    "taskbench/openmp": "6eea2e4d0a59e736629aadea2c8dadd917b7aa7f71f31900753f255b69d38028",
    "taskbench/artifacts/bin/TaskBench/release/libtbbridge.dylib": "161268ee752096172565f53c577df9366337c2bc277b3406095a31572de5d421",
    "ninja-tool/bin/ninja": "ad44480e2ba27be95a4850720983fd1b123728bb8a45c6c90670f5aa0d3e0069",
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    args = parser.parse_args()
    source = args.source.resolve(strict=True)
    for item, target in [*((s, s) for s in FILES), *RENAMED.items()]:
        src = source / item
        out = DEST / target
        if out.exists():
            raise FileExistsError(f"Use a fresh archive for staging. Already present: {out}")
        out.parent.mkdir(parents=True, exist_ok=True)
        if src.is_dir():
            shutil.copytree(src, out)
        else:
            shutil.copy2(src, out)
    for item, pin in PINS.items():
        if hashlib.sha256((DEST / item).read_bytes()).hexdigest() != pin:
            raise ValueError(f"Different cached binary: {item}")
        print(pin, item)


if __name__ == "__main__":
    main()
