# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise unsaved edits through the actual sequential Give language server."""
import json
import subprocess
from pathlib import Path

from model import require

EDITOR = Path(__file__).resolve().parents[1] / "Editor/server"
SERVER = EDITOR / "bin/Release/net10.0/Monad.LanguageServer.dll"


def session(messages):
    def frame(message):
        body = json.dumps(dict(jsonrpc="2.0", **message), ensure_ascii=False).encode()
        return f"Content-Length: {len(body)}\r\n\r\n".encode() + body

    stream = b"".join(map(frame, messages))
    proc = subprocess.run(["dotnet", SERVER], input=stream, capture_output=True, timeout=60, check=True)
    require(not proc.stderr, proc.stderr)
    rest = proc.stdout
    while rest:
        header, split, body = rest.partition(b"\r\n\r\n")
        require(split and header.startswith(b"Content-Length: "), header)
        size = int(header[16:])
        yield json.loads(body[:size])
        rest = body[size:]


def check(short, original, one, letters):
    subprocess.run(["dotnet", "build", EDITOR, "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false"],
                   check=True, timeout=120)
    uri = "file:///offline/Boxes.gv"
    manifest = '{"schema":"give.project.v3","source":"Boxes.gv"}'
    doc = {"uri": uri, "version": 1}
    messages = [
        dict(id=1, method="initialize", params={"capabilities": {}}),
        dict(method="textDocument/didOpen", params={"textDocument": dict(doc, languageId="monadsharp", text=short)}),
        dict(id=2, method="monadsharp/giveProject", params={"textDocument": doc, "manifest": manifest})
    ]
    broken_token = r'"\ud800"'
    invalid = ('namespace Demo;\r\nimport Give.Console;\r\npublic int main(int n) {\r\n'
               '    var a = "💡"; var unused = ' + broken_token + '; Console.WriteLine(a); return 0;\r\n}')
    long_token = '"' + "💡" * 86 + '"'
    changes = [original, one, invalid, invalid.replace(broken_token, long_token), letters, short]
    for version, text in enumerate(changes, 2):
        doc = dict(doc, version=version)
        messages.extend([
            dict(method="textDocument/didChange", params={"textDocument": doc, "contentChanges": [{"text": text}]}),
            dict(id=version + 1, method="monadsharp/profile", params={
                "textDocument": doc, "expectedManifest": manifest, "describeEntry": True})
        ])
    messages.extend([dict(id=9, method="shutdown", params={}), dict(method="exit", params={})])
    updates, replies = {}, {}
    for packet in session(messages):
        if packet.get("method") == "textDocument/publishDiagnostics":
            info = packet["params"]
            require(info["uri"] == uri, info)
            updates[info["version"]] = info["diagnostics"]
        elif "id" in packet:
            replies[packet["id"]] = packet
    require(replies[2]["result"]["valid"] and updates[1] == [], replies[2])
    for v, code, token, line in [(4, "GV2020", broken_token[1:-1], 3)]:
        row = changes[v - 2].splitlines()[line]
        width = lambda value: len(value.encode("utf-16-le")) // 2
        start = width(row[:row.index(token)])
        expected = {"start": {"line": line, "character": start},
                    "end": {"line": line, "character": start + width(token)}}
        require(len(updates[v]) == 1 and updates[v][0]["code"] == code and updates[v][0]["range"] == expected,
                (v, updates[v], expected))
        require(replies[v + 1].get("error", {}).get("code") == -32803, replies[v + 1])
    for v in (2, 3, 5, 6, 7):
        require(not updates[v] and replies[v + 1]["result"] == {"inputs": 1, "output": "int", "consoleApp": True},
                (updates[v], replies[v + 1]))
    print("PASS Give LSP, both Boxes wordings, 86 scalars, CRLF, supplementary UTF-16 spans, unused malformed token, refusal and repair")
