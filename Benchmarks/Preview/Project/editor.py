"""Exercise one live full-synchronization language server over the generated package."""
from pathlib import Path
import json
import subprocess
import sys
from time import perf_counter_ns

ROOT = Path(__file__).resolve().parents[3]
SERVER = ROOT / "Experiments/Editor/server/bin/Release/net10.0/Monad.LanguageServer.dll"
sys.path.insert(0, str(ROOT / "Benchmarks/Tooling"))
from stdio import frame


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


class Client:
    def __init__(self, process):
        self.process = process
        self.serial = 0
        self.diagnostics = {}

    def send(self, **data):
        self.process.stdin.write(frame(data))
        self.process.stdin.flush()

    def receive(self):
        header = self.process.stdout.readline()
        require(header.startswith(b"Content-Length: ") and self.process.stdout.readline() == b"\r\n", header)
        length = int(header.split(b":")[1])
        data = json.loads(self.process.stdout.read(length))
        if data.get("method") == "textDocument/publishDiagnostics":
            report = data["params"]
            self.diagnostics[report["uri"]] = report
        return data

    def request(self, method, error=None, **arguments):
        self.serial += 1
        self.send(id=self.serial, method=method, params=arguments)
        while True:
            answer = self.receive()
            if answer.get("id") == self.serial:
                if error is not None:
                    require(answer.get("error", {}).get("code") == error, answer)
                    return
                require("result" in answer, answer)
                return answer["result"]
            require(answer.get("method") == "textDocument/publishDiagnostics", answer)

    def notify(self, method, **arguments):
        self.send(method=method, params=arguments)

    def sync(self, doc, text, opening=False):
        start = perf_counter_ns()
        doc["version"] += 1
        if opening:
            self.notify("textDocument/didOpen", textDocument={**doc, "languageId": "monadsharp", "text": text})
        else:
            self.notify("textDocument/didChange", textDocument=doc, contentChanges=[{"text": text}])
        while True:
            answer = self.receive()
            require(answer.get("method") == "textDocument/publishDiagnostics", answer)
            report = answer["params"]
            if report["uri"] == doc["uri"]:
                require(report["version"] == doc["version"], "stale diagnostics")
                return (perf_counter_ns() - start) / 1e6, report["diagnostics"]


def at(text, needle, offset=0):
    prior = text[:text.index(needle) + offset]
    return dict(line=prior.count("\n"), character=len(prior.split("\n")[-1].encode("utf-16-le")) // 2)


def session(client, folder, trials):
    client.request("initialize", capabilities={})
    client.notify("initialized")
    files = sorted(folder.glob("*.gv"))
    text = {p.name: p.read_text() for p in files}
    docs = {p.name: dict(uri=p.resolve().as_uri(), version=0) for p in files}
    for name, doc in docs.items():
        client.sync(doc, text[name], opening=True)
    shop, tariff = docs["Shop00.gv"], docs["Tariff00.gv"]
    customer, schedule = text["Shop00.gv"], text["Tariff00.gv"]
    selected = list(docs.values())
    start = perf_counter_ns()
    response = client.request("monadsharp/givePackage", textDocuments=selected)
    initial = (perf_counter_ns() - start) / 1e6
    require(response == dict(documents=50, entries=100, valid=True), response)
    require(all(not item["diagnostics"] for item in client.diagnostics.values()), "package diagnostics")
    client.request("monadsharp/givePackage", textDocuments=selected[:1] * 2, error=-32602)
    client.request("monadsharp/givePackage", textDocuments=[shop | {"version": 0}], error=-32801)
    client.request("monadsharp/run", textDocument=shop, error=-32803)
    constructor = dict(textDocument=shop, position=at(customer, "Batch(sheets)", 2))
    definition = client.request("textDocument/definition", **constructor)
    require(definition["uri"] == tariff["uri"] and definition["range"]["start"] == at(schedule, "Batch"), definition)
    hover = client.request("textDocument/hover", **constructor)
    require("Batch(int sheets)" in str(hover), hover)
    names = client.request("textDocument/completion", textDocument=shop, position=at(customer, "Quote()"))
    require({"Quote", "sheets"}.issubset({i["label"] for i in names}), names)
    # Verify that a private function cannot be completed from the caller.
    all_words = client.request("textDocument/completion", textDocument=shop, position=at(customer, "Batch(sheets)"))
    labels = {item["label"] for item in all_words}
    require("Batch" in labels and "BaseCost" not in labels and "Printable" not in labels, labels)
    good = [schedule, schedule.replace("return sheets * 3;", "return sheets * 4;")]
    bad = schedule.replace("return sheets * 3;", "return MissingPrice(sheets);")
    repair, completion, invalid, change = [], [], [], []
    for index in range(-4, trials):
        ms, problems = client.sync(tariff, bad)
        require(len(problems) == 1 and problems[0]["code"] == "MS5106" and
                problems[0]["range"]["start"] == at(bad, "MissingPrice"), problems)
        if index == -4:
            require(client.request("textDocument/definition", **constructor) is None, "stale definition")
        fixed_ms, problems = client.sync(tariff, good[index % 2])
        require(not problems, problems)
        changed_ms, problems = client.sync(tariff, good[(index + 1) % 2])
        require(not problems, problems)
        start = perf_counter_ns()
        result = client.request("textDocument/completion", **constructor)
        response_ms = (perf_counter_ns() - start) / 1e6
        require(any(x["label"] == "Batch" and "int sheets" in x["detail"] for x in result), result)
        if index >= 0:
            invalid.append(ms)
            repair.append(fixed_ms)
            change.append(changed_ms)
            completion.append(response_ms)
    require(client.request("monadsharp/givePackage", textDocuments=[]) == dict(documents=0), "detach")
    require(client.request("monadsharp/profile", textDocument=shop) != "give-package", "stale session")
    client.request("shutdown")
    client.notify("exit")
    return dict(initialBindMs=initial, invalidEditMs=invalid, recoveryMs=repair, validEditMs=change,
                completionMs=completion, requests=client.serial, trials=trials)


def run(folder, trials):
    with subprocess.Popen(["dotnet", SERVER], stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
        try:
            result = session(Client(process), folder, trials)
            require(process.wait(timeout=10) == 0, "language server failed at shutdown")
            return result
        finally:
            if process.poll() is None:
                process.kill()


if __name__ == "__main__":
    print(json.dumps(run(Path(sys.argv[1]), int(sys.argv[2]))))
