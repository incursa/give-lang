"""Run the existing protocols serially against an exact git archive of either revision."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile

ROOT = Path(__file__).resolve().parents[2]
SUITES = ("ScoreCapture", "ScoreMore", "Ripgrep", "Rollup")
WHEEL = "68ff6c4ff3dda16762019db0591ee775954094c266f99e16212884a4e656009d"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def revision(archive):
    with tarfile.open(archive) as tar:
        name = tar.pax_headers.get("comment", "")
    require(re.fullmatch("[0-9a-f]{40}", name), "Expected a git archive with the full commit ID.")
    return name


def from_archive(suite, archive, verification, lock, cache):
    """Two original scripts pin their December study revision as a module constant.
    Supply the actual verified tar revision to both reads of that label. The
    original source, checks, deployment settings and timing drivers stay intact.
    """
    here = Path.cwd()
    with tarfile.open(archive) as tar:
        for item in tar:
            if item.isfile():
                path = (here / item.name).resolve()
                require(path.is_relative_to(here) and path.read_bytes() == tar.extractfile(item).read(),
                        f"Archive differs at {item.name}")
    sys.path.insert(0, str(here / "Benchmarks" / suite))
    rev = revision(archive)
    sys.argv = [suite, "--lock", str(lock)]
    if suite == "ScoreMore":
        import capture
        capture.REVISION = capture.lab.REVISION = rev
        sys.argv.append(str(archive))
        if not verification:
            sys.argv.extend(["--cache", str(cache)])
        main = capture.main
    elif suite == "Ripgrep":
        import run
        run.REVISION = rev
        main = run.main
    else:
        raise ValueError(suite)
    if verification:
        sys.argv.append("--verify")
    main()


def run_suite(args, suite):
    archive, path = args.archive, args.output / suite
    rev = revision(archive)
    if not args.verify:
        path.mkdir(parents=True)
        subprocess.run(["tar", "-xf", archive], cwd=path, check=True)
    print(suite, rev, flush=True)
    lock = args.output.parent / "measure.lock"

    def launch(*cmd):
        subprocess.run(cmd, cwd=path, check=True)

    py = sys.executable
    driver = Path("Benchmarks") / suite
    if suite == "ScoreCapture":
        if not args.verify:
            launch(py, "-B", driver / "capture.py", archive, "--cache", args.score_cache)
        launch(py, "-B", driver / "capture.py", archive, "--verify")
    elif suite in ("ScoreMore", "Ripgrep"):
        command = (py, "-B", Path(__file__).resolve(), archive, args.output, "--invoke", suite,
                   "--lab-cache", args.lab_cache)
        if not args.verify:
            if suite == "Ripgrep":
                launch("sh", driver / "build.sh", args.lab_cache / "native-aot-packages")
                launch(py, "-B", driver / "test_run.py")
            launch(*command)
        launch(*command, "--verify")
        if suite == "ScoreMore":
            launch(py, "-B", driver / "tests/test_capture.py")
    else:
        venv = path / "tmp/venv"
        python = venv / "bin/python"
        if not args.verify:
            require(args.wheel and sha256(args.wheel.read_bytes()).hexdigest() == WHEEL, "DuckDB wheel mismatch")
            launch(py, "-m", "venv", venv)
            launch(python, "-m", "pip", "install", "--no-index", "--no-deps", args.wheel)
            launch("sh", driver / "publish.sh", args.lab_cache / "native-aot-packages")
            launch(python, "-B", driver / "run.py", "check")
            launch(python, "-B", driver / "run.py", "measure", "--revision", rev, "--lock", lock)
            launch(python, "-B", driver / "test_rollup.py")
        launch(python, "-B", driver / "run.py", "verify")
    card = path / "tmp" / ("scorecard.json" if suite == "ScoreCapture" else "more.json")
    doc = json.loads(card.read_bytes())
    require(doc["revision"] == rev, f"{suite} reported the wrong source revision")
    print("PASS", suite, len(doc["rows"]), "rows", card, flush=True)


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("archive", type=Path, help="trusted local git archive in tar format")
    cli.add_argument("output", type=Path)
    cli.add_argument("--score-cache", type=Path)
    cli.add_argument("--lab-cache", type=Path)
    cli.add_argument("--wheel", type=Path)
    cli.add_argument("--suites", choices=SUITES, nargs="+", default=SUITES)
    cli.add_argument("--verify", action="store_true")
    cli.add_argument("--invoke", choices=("ScoreMore", "Ripgrep"), help=argparse.SUPPRESS)
    options = cli.parse_args()
    for name, value in vars(options).items():
        if isinstance(value, Path):
            setattr(options, name, value.resolve())
    if options.invoke:
        from_archive(options.invoke, options.archive, options.verify,
                     options.output.parent / "measure.lock", options.lab_cache)
    else:
        if not options.verify:
            if "ScoreCapture" in options.suites and not options.score_cache:
                cli.error("supply the populated ScoreCapture cache")
            if set(options.suites) - {"ScoreCapture"} and not options.lab_cache:
                cli.error("supply the populated ScoreMore cache")
            if "Rollup" in options.suites and not options.wheel:
                cli.error("supply the pinned DuckDB wheel")
        options.lab_cache = options.lab_cache or ROOT / "tmp"
        for key in options.suites:
            run_suite(options, key)
