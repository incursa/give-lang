"""Check archived Preview runs without executing a measured program."""
from datetime import datetime
import gzip
from hashlib import sha256
import json
import math
from pathlib import Path
import re
import sys

from campaign import BASE, COMMON, PREVIEW, SUITES
from resources import require

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Scorecard"))
import compare
from build import history, extra, sample

ORDER = ("baseline-a", "preview-a", "preview-b", "baseline-b")
CONTROLS = ("cpu", "jq", "stage1", "stage2", "ninja", "multi")
AUX = ("resources", "scaling", "meta", *CONTROLS)


def digest(data):
    return sha256(data).hexdigest()


def parse(data):
    def invalid(value):
        raise ValueError(f"Invalid JSON number {value}")
    return json.loads(data, object_pairs_hook=history.unique, parse_constant=invalid)


def clock(value):
    time = datetime.fromisoformat(value)
    require(time.utcoffset() is not None, "Unspecified time zone")
    return time


def require_rows(rows, keys, expected):
    """No row may satisfy two slots in a declared matrix."""
    index = {tuple(r[k] for k in keys): r for r in rows}
    require(len(index) == len(rows) and index.keys() == set(expected), f"Unexpected matrix for {keys}")
    return index


def require_numbers(series, n, zero=False):
    require(len(series) == n and all(type(x) in (int, float) and math.isfinite(x) and
            (x >= 0 if zero else x > 0) for x in series), f"Expected {n} measurements")


def fields(record, *keys):
    return {key: record[key] for key in keys}


class Run:
    def __init__(self, path, prior=None):
        self.path = path
        self.title = path.name
        self.preview = self.title.startswith("preview-")
        self.meta = m = parse((path / "manifest.json").read_bytes())
        self.revision = m["revision"]
        require(m["schema"] == "give.preview.measurements.v1" and m["source"] in ("commit", "tree")
                and re.fullmatch("[0-9a-f]{40}", self.revision) and (self.revision != BASE) == self.preview,
                "Unexpected revision or schema")
        require(m["driver"] == digest((HERE / "campaign.py").read_bytes()), "Unrecognized measurement driver")
        history.digest(m["archive"])
        phases = COMMON + (PREVIEW if self.preview else ())
        require(tuple(m["phases"]) == phases, "Incomplete campaign")
        last = prior.end if prior else None
        for phase in phases:
            times = m["phases"][phase]
            start, end = clock(times["started"]), clock(times["finished"])
            require((not last or last <= start) and start < end, f"Overlapping or inverted interval {phase}")
            last = end
        self.end = last
        expected = {s + ".json" for s in SUITES}
        expected.update(s + ".json.gz" for s in AUX + (PREVIEW if self.preview else ()))
        require(expected == m["files"].keys() and expected | {"manifest.json"} == {f.name for f in path.iterdir()},
                "Missing or additional files in " + self.title)
        self.data, self.hashes = {}, {}
        for name in sorted(expected):
            data = (path / name).read_bytes()
            require(digest(data) == m["files"][name], "Changed evidence " + name)
            unpacked = gzip.decompress(data) if name.endswith(".gz") else data
            key = name.split(".")[0]
            self.hashes[key] = digest(unpacked)
            self.data[key] = parse(unpacked)
        self.score = self.data["ScoreCapture"]
        self.suites = [path / (s + ".json") for s in SUITES[1:]]
        self.check()

    def __getitem__(self, key):
        return self.data[key]

    def check(self):
        for name in (*SUITES, "resources", "scaling", "meta"):
            require(self[name]["revision"] == self.revision, "Revision mismatch in " + name)
        score, replay, scale = self.score, self["resources"], self["scaling"]
        require(score["archive_sha256"] == self["meta"]["archive"] == self.meta["archive"], "Wrong archive")
        require(self["meta"]["files"] == {s + ".json": self.hashes[s] for s in CONTROLS}, "Wrong control files")
        for phase, name in [("extras", "meta"), ("resources", "resources"), ("scaling", "scaling")] + (
                [(s, s) for s in PREVIEW] if self.preview else []):
            envelope = self.meta["phases"][phase]
            require(clock(envelope["started"]) <= clock(self[name]["started"]) < clock(self[name]["finished"])
                    <= clock(envelope["finished"]) and not self[name].get("smoke", False), "Wrong interval or pilot run")
        require(replay["inputs"] == [self.hashes[s] for s in SUITES], "Unrelated resource measurements")
        require(score["runtime"] == self["ScoreMore"]["runtime"] == scale["runtime"] == "10.0.16" and
                score["host"] == scale["host"] and self["Ripgrep"]["provenance"]["sdk"] ==
                self["cpu"]["versions"]["sdk"] == self["jq"]["sdk"] == score["host"]["sdk"], "Changed toolchain")
        self.more = extra.load(self.suites, self.revision, score["host"]["cpu"], sample)
        self.primary = compare.indexed(score)
        require(len(self.primary) == 47 and len(self.more) == 11, "Missing workload")
        self.resources = require_rows(replay["rows"], ("family", "case", "workers", "engine"),
                                      self.primary.keys() | {(f, c, 1, e) for f, c in self.more
                                                             for e in ("ref", "jit", "aot")})
        for key, row in self.resources.items():
            for field in ("cpuMs", "peakBytes", "ms"):
                require_numbers([s[field] for s in row["samples"]], 9)
            if key[0] == "parsec":
                for field in ("regionMs", "regionCpuMs"):
                    require_numbers([s[field] for s in row["samples"]], 9)
                require(all(s["regionMs"] <= s["ms"] for s in row["samples"]), "Encoder exceeds process")
        require(scale["cutoff"] == 3 and scale["work"] == self.primary["queens", "N12", 1, "jit"]["work"],
                "Different scaling work")
        self.settings = [
            fields(self["ScoreMore"], "runtime", "protocol"),
            fields(self["Ripgrep"]["provenance"], "sdk", "runtime", "reference", "seed"),
            fields(self["cpu"], "versions", "rounds", "checksum", "runner", "rust"),
            fields(self["jq"], "sdk", "host", "jq_sha256", "python", "sources", "plans", "controls"),
            fields(self["stage1"], "runtime", "processors", "workers"),
            sorted({(r["raw"]["runtime"], r["raw"]["architecture"], r["raw"]["processors"])
                    for r in self["cpu"]["samples"] if r["engine"] != "rust"}),
            self["ninja"]["host"], self["multi"]["platform"],
            *(fields(self[k], "ninja_sha256", "python", "sources") for k in ("ninja", "multi")),
        ]
        self.settings.append([fields(row, "mode", "rows", "target_percent", "bytes", "sha256", "logical")
                              for row in self["jq"]["cases"] + self["jq"]["empty_controls"]])
        if self.preview:
            self.release = [
                fields(self["domain"]["build"], "runtime", "sdk", "node", "clang", "linker", "module", "api", "slots"),
                fields(self["service"]["build"], "runtime", "sdk", "module", "package"),
                fields(self["editor"], "sdk", "model", "sources"), fields(self["demand"], "plans", "cases")
            ]


def check_pair(a, b):
    require(a.settings == b.settings, "Incompatible protocols or completed work")
    rows = [*compare.compare(a.score, b.score), *compare.compare_suites(a.score, b.score, a.suites, b.suites)]
    require(len(rows) == 118, "Clock matrix changed")
    return rows


def load(folder):
    runs = {}
    prior = None
    for name in ORDER:
        prior = runs[name] = Run(folder / name, prior)
    a, b, c, d = runs.values()
    for x, y in ((a, d), (b, c)):
        require(fields(x.meta, "revision", "source", "archive") == fields(y.meta, "revision", "source", "archive"),
                "Repetitions must use the same archive")
        check_pair(x, y)
    require(b.release == c.release, "Unmatched release repeat")
    return runs, [check_pair(a, b), check_pair(d, c)]
