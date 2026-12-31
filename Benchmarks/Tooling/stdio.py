"""Exercise full-sync edits in one live language-server process using LSP framing."""
import json
import subprocess
from time import perf_counter_ns

URI = "untitled:Pairs.msf"


def check(condition, message):
    if not condition:
        raise ValueError(message)


def frame(message):
    body = json.dumps({"jsonrpc": "2.0", **message}, ensure_ascii=False).encode()
    return f"Content-Length: {len(body)}\r\n\r\n".encode() + body


def responses(data):
    offset = 0
    while offset < len(data):
        end = data.index(b"\r\n\r\n", offset)
        fields = dict(line.split(": ", 1) for line in data[offset:end].decode("ascii").split("\r\n"))
        length = int(fields["Content-Length"])
        offset = end + 4
        check(0 < length <= len(data) - offset, "Truncated server response")
        yield json.loads(data[offset:offset + length])
        offset += length


def session(server, snapshots):
    # The real server handles these frames sequentially. Batch them so a hung
    # or malformed response is covered by a single portable process timeout.
    messages = [{"id": 0, "method": "initialize", "params": {"capabilities": {}}},
                {"method": "initialized", "params": {}}]
    for version, (source, manifest) in enumerate(snapshots, 1):
        doc = {"uri": URI, "version": version}
        if version == 1:
            messages.append({"method": "textDocument/didOpen", "params": {
                "textDocument": {**doc, "languageId": "monadsharp", "text": source}}})
        else:
            messages.append({"method": "textDocument/didChange", "params": {
                "textDocument": doc, "contentChanges": [{"text": source}]}})
        if version == 2:
            messages.append({"id": "stale", "method": "monadsharp/explainLibrary", "params": {
                "textDocument": {**doc, "version": 1}, "manifest": manifest}})
        messages.append({"id": version, "method": "monadsharp/explainLibrary",
                         "params": {"textDocument": doc, "manifest": manifest}})
    messages.extend([{"method": "textDocument/didClose", "params": {"textDocument": {"uri": URI}}},
                     {"id": "stop", "method": "shutdown"}, {"method": "exit"}])
    payload = b"".join(map(frame, messages))
    start = perf_counter_ns()
    result = subprocess.run(["dotnet", server], input=payload, stdout=subprocess.PIPE, check=True, timeout=60)
    elapsed = perf_counter_ns() - start
    replies = {}
    for message in responses(result.stdout):
        if message.get("method") == "textDocument/publishDiagnostics":
            continue  # Standalone-program diagnostics are unrelated to library binding.
        key = message["id"]
        check(key not in replies, f"Duplicate response {key}")
        replies[key] = message
    check(replies[0]["result"]["capabilities"]["textDocumentSync"] == 1, "Expected full sync")
    check(replies["stop"]["result"] is None, "Unexpected shutdown")
    stale = replies["stale"]["error"]["code"]
    check(stale == -32801, "Stale revision was not rejected")
    previews = []
    for version in range(1, len(snapshots) + 1):
        reply = replies[version]
        check("result" in reply, f"Preview failed: {reply.get('error')}")
        preview = reply["result"]
        check((preview["uri"], preview["version"]) == (URI, version), "Response for another revision")
        previews.append(preview)
    return previews, {"sessionNs": elapsed, "requestBytes": len(payload),
                      "responseBytes": len(result.stdout), "staleError": stale}
