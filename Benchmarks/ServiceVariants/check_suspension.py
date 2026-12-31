"""Replay both independent studies, their lifetime outputs and the held allocation totals."""
from contextlib import redirect_stdout
import gzip
import io
import json
from statistics import median

from render import render
from series import HERE, SEQ, TRACE, require, run

PAIRS = (
    ("09", "shared09", "22d755087051a6773a0fd25b6da300b8cebfc23e1b2e673f87f072b8ab01e52f",
     "e6de44b196f913b90677d579bf53b44bf0c5dca75458ce5f2d26515127e79a38",
     "262d526c8285d620c4fbeb8b990a78f8b0c69fa8a9bc2bafd8515ecb5d383941"),
    ("10", "combo10", "83fa874f5819cead627f8a6fe709b9f262345af1ba9d7cf79cec0ee1917b8a6d",
     "6b091c02b4f13a1104b2da3d994b5e86138a15dfdee5bdce9f9a4bb89e83f953",
     "f595aa147fcbd5d5b0d3f884d5487b42f06158b7eb0f25604f490a63ae77ecd0")
)


def check_lifetime(log, pins):
    records = log["out.jsonl"]
    require(len(records.splitlines()) == 80 and
            run.sha(records.encode()) == "f37972b14b9c3bdf861b5b2a4fbc1fe93121c990d304f572d980f2da3d8c44c9",
            "parity observations")
    require(log["lifetime.txt"].splitlines() == [
        f"tracing={trace} install={install} held=0 dropped=0"
        for trace in (False, True) for install in (False, True)], "provider retention")
    for field in ("lifetime.stderr", "parity.stderr"):
        dlls = dict(line.split() for line in log[field].splitlines())
        for name, key in (("Quoting", "assemblySha256"), ("Monad.Runtime", "runtimeSha256")):
            require(dlls[key].lower() == pins["files"][f"attribution/jit/{name}.dll"], "wrong DLL")


def held(rows, rt):
    totals = {}
    for row in rows:
        block, case, mode, build, arm = row["key"]
        if case != "quote-held" or mode != rt:
            continue
        lines = row["output"].splitlines()
        require(lines[1].split("|")[:5] == ["2048"] * 5, "held provider counts")
        totals[block, build, arm] = sum(int(line.split("|")[3]) for line in lines[3:19]) / 131072
    require(len(totals) == 72, "held launch count")
    def column(build, arm):
        return [totals[b, build, arm] for b in range(1, 13)]
    prior = column("baseline", "give")
    give, direct, matched = [column("candidate", a) for a in ("give", "direct", "matched")]
    print(rt, "B/request, previous Give, new Give, direct, matched", *(median(x) for x in (prior, give, direct, matched)))
    for name, values in (("previous", prior), ("direct", direct), ("matched", matched)):
        delta = [a - b for a, b in zip(give, values, strict=True)]
        print("Give minus", name, "min / median / max", min(delta), median(delta), max(delta))


def main():
    path = HERE / "lifetime.json.gz"
    require(run.digest(path) == "ef326cc2f26ae60f365291fbb33a1cb075a58d1be01ade5b73047d45da55c78c", "control log")
    logs = json.loads(gzip.decompress(path.read_bytes()))
    prior = None
    for slot, variant, patch, digest, manifest in PAIRS:
        file = HERE / f"slot{slot}.json.gz"
        out = io.StringIO()
        with redirect_stdout(out):
            render(file, digest, manifest)
        require(out.getvalue().encode() == (HERE / f"Slot{slot}.md").read_bytes(), "rendered report")
        data = json.loads(gzip.decompress(file.read_bytes()))
        builds = data["pins"]["builds"]
        require(data["pins"]["variant"] == variant and
                builds["candidate"]["overlays"] == [SEQ, TRACE, patch], "patch chain")
        identity = (builds["baseline"], data["pins"]["shared"], data["checks"], [r["key"] for r in data["rows"]])
        require(prior is None or identity == prior, "different baseline, schedule or controls")
        prior = identity
        check_lifetime(logs[variant + "/seq"], builds["baseline"])
        check_lifetime(logs[variant + "/" + variant], builds["candidate"])
        print("PASS", variant, "432 launches, both parity and lifetime checks, exact report")
        for rt in run.RUNTIMES:
            held(data["rows"], rt)


if __name__ == "__main__":
    main()
