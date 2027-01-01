# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""A line-at-a-time client and independent checks for the Apps debugger protocol."""

import json
import math
import queue
import subprocess
import tempfile
import threading
from contextlib import contextmanager

TIMEOUT = 15  # Watchdog for a missing message or a stuck process, not a read latency target.


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"duplicate JSON key {key}")
        result[key] = value
    return result


class Session:
    def __init__(self, process):
        self.process = process
        self.lines = queue.Queue()
        # Consume through EOF even while the driver withholds stdin. This catches
        # extra messages already read ahead by Python and works on Windows pipes.
        self.reader = threading.Thread(target=self._read, daemon=True)
        self.reader.start()

    def _read(self):
        for line in self.process.stdout:
            self.lines.put(line)
        self.lines.put(b"")

    def _line(self):
        try:
            return self.lines.get(timeout=TIMEOUT)
        except queue.Empty as exc:
            raise AssertionError("timed out waiting for debugger output or EOF") from exc

    def message(self):
        line = self._line()
        require(line.endswith(b"\n"), f"unexpected EOF or truncated message: {line[:200]!r}")
        value = json.loads(line.decode("utf-8"), object_pairs_hook=unique)
        require(isinstance(value, dict) and "kind" in value, f"expected JSON object: {line[:200]!r}")
        return value

    def hold(self, seconds):
        try:
            extra = self.lines.get(timeout=seconds)
        except queue.Empty:
            require(self.process.poll() is None, "debugger exited while paused")
            return
        raise AssertionError(f"output or EOF before acknowledgement: {extra[:200]!r}")

    def command(self, command):
        require(self.lines.empty(), f"debugger advanced before {command!r}")
        if command is None:
            self.process.stdin.close()
        else:
            self.process.stdin.write(command.encode("ascii") + b"\n")
            self.process.stdin.flush()

    def end(self):
        # Leave stdin open for 'next' and 'stop'. An accidental dependency on EOF
        # would otherwise look like an orderly exit.
        code = self.process.wait(timeout=TIMEOUT)
        extra = self._line()
        require(not extra, f"unexpected trailing output: {extra[:200]!r}")
        require(code == 0, f"debugger exited with {code}")


@contextmanager
def launch(dll, path, *args):
    with tempfile.TemporaryFile(dir=path.parent) as err:
        with subprocess.Popen(["dotnet", str(dll), "debug", str(path), *args],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=err) as process:
            session = Session(process)
            try:
                yield session
            finally:
                if process.poll() is None:
                    process.kill()
                process.wait(timeout=TIMEOUT)
                session.reader.join(timeout=TIMEOUT)
                err.seek(0)
                errors = err.read().decode("utf-8", errors="replace")
                require(not errors, f"debugger stderr: {errors}")


def site_text(source, site):
    """Slice using one-based, end-exclusive UTF-16 coordinates, including across CRLF."""
    lines = source.splitlines(keepends=True)

    def position(line, column):
        require(1 <= line <= len(lines), f"line outside source: {site}")
        text = lines[line - 1].rstrip("\r\n")
        offset = (column - 1) * 2
        data = text.encode("utf-16-le")
        require(0 <= offset <= len(data), f"column outside source: {site}")
        prefix = data[:offset].decode("utf-16-le")
        return sum(map(len, lines[:line - 1])) + len(prefix)

    start = position(site["line"], site["column"])
    end = position(site["endLine"], site["endColumn"])
    require(start < end, f"empty or reversed site: {site}")
    return source[start:end]


def check_program(program, path):
    require(program["kind"] == "program", "missing program header")
    require(program["path"] == str(path), "debugger used a different path")
    require(program["source"] == path.read_bytes().decode("utf-8"), "source snapshot changed")
    graph, sites = program["graph"], program["sites"]
    ids = [n["id"] for n in graph["nodes"]]
    require(len(set(ids)) == len(ids) and set(ids) == set(sites), "graph/site mismatch")
    require(graph["outputs"]["result"] in sites, "unmapped output")
    lines = program["source"].splitlines()
    for node in graph["nodes"]:
        site = sites[node["id"]]
        site_text(program["source"], site)
        calls = site["calls"]
        require(calls[0] == "main" and calls[-1] == site["function"] == node["function"],
                f"incorrect stack for {node['id']}")
        require(len(calls) == 1 + len(site["callLines"]), f"missing call sites for {node['id']}")
        for callee, line in zip(calls[1:], site["callLines"]):
            require(1 <= line <= len(lines) and callee in lines[line - 1],
                    f"wrong invocation line for {node['id']}: {site}")


def check_start(node, settled):
    """Validate prerequisites against only the events visible at this point."""
    def value(key):
        require(key in settled and settled[key]["kind"] == "ok",
                f"{node['id']} started before {key} provided a value")
        return settled[key]["value"]

    for guard in node["guards"]:
        require((value(guard["id"]) != 0) == guard["nonzero"], f"disabled start: {node['id']}")
    for key in node["success"]:
        require(key in settled and settled[key]["kind"] in ("ok", "skipped"),
                f"{node['id']} lacks permission from {key}")
    for key in node["order"]:
        require(key in settled, f"{node['id']} started before {key} settled")
    inputs = node["inputs"]
    if node["op"] == "select":
        value(inputs[1] if value(inputs[0]) != 0 else inputs[2])
    else:
        for key in inputs:
            value(key)


def check_trace(program, events):
    """Check every prefix. A publication and a cancellation request are not settlements."""
    graph = program["graph"]
    nodes = {n["id"]: n for n in graph["nodes"]}
    result = graph["outputs"]["result"]
    inputs = {i["name"]: i for i in program["manifest"]["inputs"]}
    active, settled, requests = set(), {}, set()
    peak, published, last_ms = 0, None, 0
    for event in events:
        kind, key, ms = event["kind"], event["id"], event["ms"]
        value, error = event["value"], event["error"]
        require(math.isfinite(ms) and ms >= last_ms, f"invalid timestamp: {event}")
        last_ms = ms
        require(value is None or type(value) is int, f"invalid value: {event}")
        require(key in nodes, f"unmapped event: {event}")
        if kind != "failed" and kind != "canceled":
            require(error is None, f"unexpected error: {event}")
        if kind not in {"ok", "publish", "drain"}:
            require(value is None, f"premature or unexpected value: {event}")
        if kind == "drain":
            require(event is events[-1] and key == result and not active and settled.keys() == nodes.keys(),
                    f"premature drain: {event}")
            require(value == published == settled[result]["value"], f"wrong final value: {event}")
            continue
        require(event["resource"] == nodes[key]["resource"], f"resource mismatch: {event}")
        if kind == "publish":
            require(key == result and published is None and value is not None
                    and key in settled and settled[key]["value"] == value, f"invalid publication: {event}")
            published = value
            continue
        require(key not in settled, f"transition after terminal event: {event}")
        if kind == "start":
            require(key not in active, f"duplicate start: {event}")
            check_start(nodes[key], settled)
            active.add(key)
            delayed = sum(nodes[k]["op"] == "read" and inputs[nodes[k]["resource"]]["delayMs"] > 0
                          for k in active)
            peak = max(peak, delayed)
            require(peak <= program["settings"]["maxReads"], "read capacity exceeded")
        elif kind == "cancel-request":
            require(key in active and key not in requests and inputs[event["resource"]]["cancelable"],
                    f"invalid cancellation request: {event}")
            requests.add(key)
        else:
            require(kind in {"ok", "failed", "blocked", "skipped", "canceled"}, f"unknown transition: {event}")
            queued = kind == "canceled" and error == "unused before start"
            attempted = kind not in {"blocked", "skipped"} and not queued
            require((key in active) == attempted, f"start/settlement mismatch: {event}")
            if kind == "failed":
                require(error == "injected" and event["resource"] == program["settings"]["fail"],
                        f"unexpected failure: {event}")
            if kind == "canceled":
                require(queued or key in requests, f"unsolicited cancellation: {event}")
            require((value is not None) == (kind == "ok"), f"invalid terminal value: {event}")
            active.discard(key)
            settled[key] = event
    return peak
