"""Offline anchors and deployment verification for the integrated service comparison."""
from functools import lru_cache
import gzip
import json
import platform

from protocol import (BUILDS, CALLERS, HERE, IDS, INPUT, ORDERS, ROOT, balance, check_schedule,
                      companion, directory, quote, require, run)

ANCHORS = {
    "signed": ("ServiceLatency/slot04.json.gz", "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e"),
    "quote": ("ServiceVariants/slot20.json.gz", "6985eccd28c1d3960e0289ab374f21ec71ad05c1344cba767d8bf1c6ff7d4568"),
    "directory": ("ServiceDirectory/slot18.json.gz", "d38d5a46c4b261645a4506271d18b7f8be84b7c5304a3c787d90f2657ef3a087"),
    "balance": ("ServiceJoin/slot22.json.gz", "b6eb19fde5deeff958009a9b1ecdc1c7893bfea517529b7470939847c098cc60"),
    "closed": ("ServiceCore/slot21.json.gz", "1bd91749538f04699cc9b1d58fd83b8d05ccc1f7c86ab4f7fc333e7ea8300b2d"),
}
DRIVERS = dict(quote=("variants/attribution", "Attribution", "Quoting.dll"),
               directory=("directory", "Directory", "MatchedFlows.dll"),
               balance=("balance", "Balance", "MatchedFlows.dll"))
PLANS = dict(Quote="188a87449ac02fc9cb70ed8d2fc582e1be82058882861cd13eb741b0cd73f623",
             extra=directory.PLAN)
RUNTIME = "Monad.Runtime.dll"


@lru_cache(None)
def anchor(key):
    filename, digest = ANCHORS[key]
    path = HERE.parent / filename
    require(run.digest(path) == digest, filename)
    bundle = json.loads(gzip.decompress(path.read_bytes()))
    return bundle["pins"], bundle.get("checks")


def shared():
    check_schedule(ORDERS["ordinary"])
    sources = {}
    for batch in (quote.shared()["sources"], directory.common()["files"], balance.common()["files"],
                  companion.common()["sources"]):
        sources.update(batch)
    for name in ("ServiceFollowup/capture.py", "ServiceFollowup/replay.py", "ServiceFollowup/extra.py",
                 "ServiceFollowup/build.sh", "ServiceFollowup/controls.sh", "ServiceFollowup/Controls.cs",
                 "ServiceFollowup/Controls.csproj", "ServiceFollowup/check.py", "ScoreCapture/packages.json"):
        path = HERE.parent / name
        sources[str(path.relative_to(ROOT))] = run.digest(path)
    for name in ("Protocol.md", "integrate.py", "admission.py", "protocol.py", "test_integrated.py"):
        sources[str((HERE / name).relative_to(ROOT))] = run.digest(HERE / name)
    return dict(archives={k: sha for k, (_, sha) in ANCHORS.items()}, files=sources,
                orders={k: run.sha(run.encode(v)) for k, v in ORDERS.items()},
                input=run.sha(IDS), controls=run.CONTROLS)


def inspect(work, name):
    folder = work / name
    api = run.load(folder / "lib/api.json")
    info = run.load(folder / "inspect.json")
    asm = "Quoting.dll" if name == "Quote" else "MatchedFlows.dll"
    for lib, key in ((asm, "assemblySha256"), (RUNTIME, "runtimeSha256")):
        require(api[key].lower() == run.digest(folder / "lib" / lib), lib)
    return dict(plan=info["planSha256"], sources=info["sources"], api=api, inspection=run.digest(folder / "inspect.json"),
                routes={e["name"]: e["cil"] for e in info["exports"] if e["name"] != "Labels"})


def files(folder):
    return {rt: companion.files(folder / rt) for rt in run.RUNTIMES}


def build(work):
    for path in (work / INPUT, work / "variants" / INPUT):
        require(path.read_bytes() == IDS, "ordinary inputs")
    compiler = {p.name: run.digest(p) for p in sorted((work / "build/bin/Library/release").glob("*.dll"))}
    drivers = {}
    for key, (path, _, _) in DRIVERS.items():
        folder = work / path
        drivers[key] = dict(generated={p.name: run.digest(p) for p in sorted(folder.glob("*.cs"))},
                            files=files(folder))
    return dict(compiler=compiler, drivers=drivers, projects={k: inspect(work, k) for k in PLANS})


def closed_build(work):
    require((work / "ids.bin").read_bytes() == IDS, "closed inputs")
    compiler = work / "check/bin/ProviderContractChecks/release"
    for suffix in ("msf", "msproj.json"):
        name = "Quote." + suffix
        require(run.digest(compiler / "Rules" / name) == run.digest(HERE.parent / "MatchedNext/Service" / name), name)
    return dict(compiler=companion.files(compiler), generated=companion.files(work / "sources"),
                lib=companion.files(work / "lib"), images={k: files(work / k) for k in ("original", "companion")})


def release(args):
    # Explicit files only. Evidence is provided by the owner, not executed by the harness.
    require(run.digest(args.archive) == anchor("signed")[0]["builds"]["baseline"]["quoteBuild"]["source"]["archive"],
            "baseline archive")
    require(run.digest(args.seq_patch) == quote.SEQ, "seq")
    require(run.digest(args.release) == args.release_sha256, "release input")
    require(all(p.is_file() and p.stat().st_size > 0 for p in args.proof), "empty evidence")
    proof = {p.name: run.digest(p) for p in args.proof}
    require(proof and len(proof) == len(args.proof), "supply unique evidence filenames")
    return dict(archive=run.digest(args.archive), seq=quote.SEQ, release=args.release_sha256,
                release_name=args.release.name, proof=proof)


def freeze(args, roots):
    return dict(shared=shared(), host=quote.capture.host(), python=platform.python_version(),
                source=release(args), ordinary={k: build(roots[k]) for k in BUILDS},
                closed=closed_build(roots["closed"]))


def verify_image(image, program, service, digest, runtime):
    require(set(image) == set(run.RUNTIMES) and all(image[t][program] for t in run.RUNTIMES), program)
    require(image["jit"][service] == digest and image["jit"][RUNTIME] == runtime, service)


def verify_ordinary(builds):
    require(set(builds) == set(BUILDS), "revision set")
    signed = anchor("signed")[0]["builds"]
    for version, historical in (("signed", "baseline"), ("seq", "candidate")):
        prior = signed[historical]
        require(builds[version]["compiler"] == prior["quoteBuild"]["compiler"], version + " toolchain")
        for name, (_, _, lib) in DRIVERS.items():
            image = builds[version]["drivers"][name]["files"]
            for file in (RUNTIME, lib):
                require(image["jit"][file] == prior["files"]["latency/jit/" + file], version + file)
            if version == "seq":
                pinned = anchor(name)[0]["builds"]["baseline"]["files"]
                prefix = "attribution/" if name == "quote" else ""
                actual = {prefix + rt + "/" + f: v for rt in image for f, v in image[rt].items()}
                require(actual == pinned, name + " seq deployment")
    for version, candidate in builds.items():
        runtime = candidate["compiler"][RUNTIME]
        require("Monad.Library.dll" in candidate["compiler"], "compiler missing")
        for name, (_, exe, lib) in DRIVERS.items():
            project = "Quote" if name == "quote" else "extra"
            info = candidate["projects"][project]
            reference = builds["signed"]["projects"][project]
            require(info["plan"] == PLANS[project] and info["sources"] == reference["sources"], "plan " + name)
            api = info["api"]
            require(api["exports"] == reference["api"]["exports"], "API " + name)
            require(api["runtimeSha256"].lower() == runtime, "emitter runtime")
            driver = candidate["drivers"][name]
            verify_image(driver["files"], exe, lib, api["assemblySha256"].lower(), runtime)
            old = anchor(name)[0]["builds"]["baseline"]
            require(driver["generated"] == old["generated"], name + " source")
            route = info["routes"][name.title()]
            strategy = ("async-sequence", "sequential-int32")
            if name == "balance":
                strategy = (("async-independent", "independent-int-pair") if version == "final"
                            else ("async-frame", "independent-admissions"))
            require((route["strategy"], route["reason"]) == strategy, name + " lowering")
            require(route["async"]["callbackSites"] == (2 if name == "balance" else 3), "provider count")
    require(len({v["compiler"][RUNTIME] for v in builds.values()}) == 3, "runtime identity")


def verify(pins):
    require(pins["shared"] == shared(), "source, inputs or order")
    signed = anchor("signed")[0]["builds"]["baseline"]["quoteBuild"]
    require(pins["host"] == signed["host"], "host or SDK drift")
    source = pins["source"]
    require(all(len(bytes.fromhex(x)) == 32 for x in source["proof"].values()), "proof digest")
    require(source["archive"] == signed["source"]["archive"] and source["seq"] == quote.SEQ
            and source["proof"] and len(bytes.fromhex(source["release"])) == 32, "source identity")
    verify_ordinary(pins["ordinary"])
    closed = pins["closed"]
    old = anchor("closed")[0]
    require(closed["generated"] == old["generated"], "closed caller")
    require(closed["images"]["original"] == old["images"]["original"], "closed seq")
    runtime = pins["ordinary"]["final"]["compiler"][RUNTIME]
    require(closed["compiler"][RUNTIME] == runtime == closed["lib"][RUNTIME], "closed runtime")
    verify_image(closed["images"]["companion"], "Closed", "Quoting.dll", closed["lib"]["Quoting.dll"], runtime)
    ordinary = pins["ordinary"]["final"]["drivers"]["quote"]["files"]["jit"]["Quoting.dll"]
    require(closed["lib"]["Quoting.dll"] != ordinary, "missing companion")


def validate_checks(checks):
    require(all(set(c) == set(CALLERS) for c in checks["ordinary"].values()), "ordinary callers")
    require(set(checks) == {"ordinary", "closed"} and set(checks["ordinary"]) == set(BUILDS), "controls")
    for name in CALLERS:
        prior = anchor(name)[1]["baseline"]
        require(all(checks["ordinary"][version][name] == prior for version in BUILDS), name + " checks")
    require(checks["closed"] == companion.checks() == anchor("closed")[1], "closed checks")


def checks(roots):
    evidence = dict(ordinary={v: {k: module.checks(roots[v]) for k, module in CALLERS.items()} for v in BUILDS},
                    closed=companion.checks(roots["closed"]))
    validate_checks(evidence)
    return evidence
