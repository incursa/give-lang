# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build a self-contained source kit for an installed .NET 10 SDK and test the extracted ZIP."""
import base64
import html
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

HERE = Path(__file__).resolve().parent
EXP = HERE.parent
TEMP = EXP.parent / "tmp"
NOTICES = {
    "LICENSE": EXP.parent / "LICENSE",
    "NOTICE": EXP.parent / "NOTICE",
    "Unicode-LICENSE.txt": EXP / "ConsolePortable/Unicode-LICENSE.txt",
}


def run(directory, *command, expect=0, stdin=None):
    result = subprocess.run(command, cwd=directory, input=stdin, text=True, capture_output=True, timeout=120)
    if result.returncode != expect:
        raise RuntimeError(f"{command} exited {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout + result.stderr


def check(condition, message):
    if not condition:
        raise ValueError(message)


def pack(work):
    payload = NOTICES.copy()
    for project, name in (("Library", "Monad.Library"), ("ClrDiscovery", "Monad.ClrDiscovery"),
                          ("Adapters/Generator", "Generator"), ("PlanRunner", "PlanRunner"),
                          ("PlanWasm", "Monad.PlanWasm")):
        out = work / project
        run(EXP, "dotnet", "publish", project, "-c", "Release", "-m:1", "-o", out,
            "--no-self-contained", "-p:UseAppHost=false", "--artifacts-path", work / "artifacts",
            "-p:DebugType=None", "-p:DebugSymbols=false",
            "-p:IncludeSourceRevisionInInformationalVersion=false", "-p:EnableSourceControlManagerQueries=false")
        for file in (name + ".dll", name + ".deps.json", name + ".runtimeconfig.json"):
            payload["Tools/" + file] = out / file
    for file in ("Monad.Compiler.dll", "Monad.Computation.dll", "Monad.MapExecution.dll", "Monad.Runtime.dll"):
        payload["Tools/" + file] = work / "Library" / file
    payload["Tools/MonadSharp.targets"] = EXP / "BuildIntegration/MonadSharp.targets"
    payload["Host/Preview.csproj"] = HERE / "Preview.csproj"
    payload["README.md"] = HERE / "QuickStart.md"
    payload["CallbackGuide.md"] = EXP / "ClrDiscovery/README.md"
    payload["NuGet.Config"] = HERE / "Offline.config"
    for pattern in ("Host/*.cs", "Rules/*.msf", "Rules/*.msproj.json", "fixtures/*.csv"):
        for file in (EXP / "BatchPilot").glob(pattern):
            payload[file.parent.name + "/" + file.name] = file
    run(work, "dotnet", payload["Tools/Monad.Library.dll"], "build",
        EXP / "BatchPilot/Rules/Grocery.msproj.json", work / "compiled")
    for file in ("Grocery.dll", "Monad.Runtime.dll", "Grocery.xml", "api.json"):
        payload["Compiled/" + file] = work / "compiled" / file
    for name in ("Stock.csproj", "Program.cs", "Rules/Stock.msf", "Rules/Stock.msproj.json"):
        payload["Stock/" + name] = HERE / "Stock" / name
    for pattern in ("*.cs", "*.csproj", "README.md", "Rules/*.msf", "Rules/*.msproj.json"):
        for project in ("Dialogue", "ResourcePilot"):
            for file in (EXP / project).glob(pattern):
                payload[file.relative_to(EXP).as_posix()] = file
    pilot = EXP.parent / "Benchmarks/StreamPilot"
    for pattern in ("*.cs", "*.csproj", "Rules/*.msf", "Rules/*.msproj.json"):
        for file in pilot.glob(pattern):
            payload["StreamPilot/" + file.relative_to(pilot).as_posix()] = file
    plan = work / "dialogue.json"
    module = work / "dialogue.wasm"
    plan.write_text(run(work, "dotnet", payload["Tools/Monad.Library.dll"], "plan",
        EXP / "Dialogue/Rules/Dialogue.msproj.json"), encoding="utf8")
    run(work, "dotnet", payload["Tools/Monad.PlanWasm.dll"], "build", plan, module)
    payload["Plans/dialogue.json"] = plan
    payload["Plans/dialogue.wasm"] = module
    viewer = EXP / "PlanViewer"
    for name in ("build.py", "viewer.js", "trace.js", "page.html", "style.css", "plan.schema.json"):
        payload["Viewer/" + name] = viewer / name
    for name, project, flags in (
        ("Dialogue", EXP / "Dialogue/Rules/Dialogue.msproj.json", []),
        ("Cursors", EXP / "ResourcePilot/Rules/Cursors.msproj.json", []),
        ("Latency", pilot / "Rules/Latency.msproj.json", ["--stream", "Route"]),
    ):
        data, page_path = work / (name + ".inspect.json"), work / (name + ".html")
        data.write_text(run(work, "dotnet", payload["Tools/Monad.Library.dll"], "inspect",
                            project, *flags), encoding="utf8")
        run(work, sys.executable, viewer / "build.py", data, "-o", page_path)
        payload["Plans/" + data.name] = data
        payload["Plans/" + page_path.name] = page_path
    page = (HERE / "Dialogue.html").read_text(encoding="utf8")
    # Conversation.html also ships on its own, without the .NET runtime or ZIP.
    for name in ("LICENSE", "NOTICE"):
        page = page.replace(f"__{name}__", html.escape(NOTICES[name].read_text(encoding="utf8")))
    page = page.replace("__TEXT__", (EXP / "Text/browser.js").read_text(encoding="utf8"))
    page = page.replace("__HOST__", (EXP / "PlanBrowser/browser.js").read_text(encoding="utf8"))
    page = page.replace("__PLAN__", plan.read_text(encoding="utf8").replace("<", r"\u003c"))
    page = page.replace("__WASM__", base64.b64encode(module.read_bytes()).decode("ascii"))
    source = (EXP / "Dialogue/Rules/Conversation.msf").read_text(encoding="utf8")
    output = work / "Conversation.html"
    output.write_text(page.replace("__SOURCE__", html.escape(source)), encoding="utf8")
    payload["Conversation.html"] = output
    # Package a second, independent caller. Generate against exactly the API
    # shipped with the DLL, and verify the generated source after extraction.
    adapters = EXP / "Adapters"
    lib = work / "dispatch"
    run(work, "dotnet", payload["Tools/Monad.Library.dll"], "build",
        adapters / "Delivery/Delivery.msproj.json", lib)
    for file in ("DispatchRules.dll", "Monad.Runtime.dll", "DispatchRules.xml", "api.json"):
        payload["Typed/lib/" + file] = lib / file
    for pattern in ("Delivery/*.msf", "Delivery/*.json", "Consumer/*.cs", "Consumer/*.csproj"):
        for file in adapters.glob(pattern):
            payload["Typed/" + file.parent.name + "/" + file.name] = file
    for name, schema in (("Delivery", "adapter"), ("Pickup", "pickup")):
        source = work / (name + ".g.cs")
        run(work, "dotnet", payload["Tools/Generator.dll"], "generate", lib / "api.json",
            adapters / ("Delivery/" + schema + ".json"), source)
        payload["Typed/Consumer/" + source.name] = source
    payload["Typed/Guide.md"] = adapters / "README.md"
    archive = work / "MonadSharp-Preview.zip"
    with ZipFile(archive, "w") as package:
        for path, source in sorted(payload.items()):
            package.writestr(ZipInfo(path), source.read_bytes(), compress_type=ZIP_DEFLATED)
    return archive


def verify(archive, work):
    sample = work / "unpacked preview"
    with ZipFile(archive) as package:
        for name, source in NOTICES.items():
            check(package.namelist().count(name) == 1 and package.read(name) == source.read_bytes(),
                  f"Missing or incorrect preview notice: {name}")
        package.extractall(sample)
    project = ("dotnet", "run", "-c", "Release", "--project", "Host")
    check("14475 cents" in run(sample, *project), "Default batch failed")
    def callbacks():
        output = run(sample, *project, "--", "fixtures/orders.csv", "--jobs", "4", "--trace")
        rows = [json.loads(line) for line in output.splitlines() if line.startswith("{")]
        check(len(rows) == 4, output)
        for row in rows:
            events = row["trace"]
            check([e["sequence"] for e in events] == list(range(1, len(events) + 1)), "Mixed row traces")
            check([e["phase"] for e in events] == ["start", "ok"] * (len(events) // 2), output)
        return [[e["import"] for e in r["trace"] if e["phase"] == "start"] for r in rows]

    free = ["FetchQuote", "UnitCents"]
    paid = [*free, "DeliveryCents"]
    check(callbacks() == [paid, free, paid, paid], "Wrong delivery admission")
    mixed = run(sample, *project, "--", "fixtures/mixed.csv", "--jobs", "2", expect=2)
    check("2 accepted, 6 rejected" in mixed, mixed)
    tool = sample / "Tools"
    stream = ("dotnet", "run", "-c", "Release", "--project", "StreamPilot")
    check("packets=7 details=2 summaries=5 windows=4" in run(sample, *stream), "Stream demo failed")
    check("PASS byte parity for 4097 packets" in run(sample, *stream, "--", "--test"), "Stream tests failed")
    stream_api = next((sample / "StreamPilot/obj").rglob("compiled/api.json"))
    info = json.loads(stream_api.read_bytes())["exports"][0]["stream"]
    check(info["method"] == "RouteStream" and not info["invert"] and
          [b["operation"] for b in info["bindings"]] ==
          ["host.Summarize", "host.Escalate", "host.Detail", "host.Publish"], "Incorrect stream metadata")
    # Even a case-only edit must invalidate an otherwise identical successful build.
    invalid = run(sample, "dotnet", "build", "StreamPilot", "-c", "Release",
                  "-p:MonadSharpStream=route", expect=1)
    check("Stream item must be an exported function" in invalid and not stream_api.exists(),
          "Stale stream artifact survived an invalid property")
    check("packets=7" in run(sample, *stream), "Stream build did not recover")
    cursors = run(sample, "dotnet", "run", "-c", "Release", "--project", "ResourcePilot")
    check("left=4 right=8" in cursors and "PASS mixed scopes" in cursors, cursors)
    dialogue = ("dotnet", "run", "-c", "Release", "--project", "Dialogue", "--")
    checks = run(sample, *dialogue, "--test")
    check("PASS 8 dialogue" in checks and "PASS 3 session" in checks, "Dialogue tests failed")
    script = "Ada\nBath\n"
    transcript = "What is your name?\nWhich city are you in?\nHello, Ada from Bath\n"
    check(transcript in run(sample, *dialogue, stdin=script), "Console mismatch")
    runner = ("dotnet", tool / "PlanRunner.dll")
    check(transcript in run(sample, *runner, "run", "Plans/dialogue.json", "Meet",
        "What is your name?", "Which city are you in?", "stdin", "en", " from ", stdin=script),
        "Independent host mismatch")
    plan = json.loads((sample / "Plans/dialogue.json").read_bytes())
    inspect = json.loads((sample / "Plans/Dialogue.inspect.json").read_bytes())
    check(plan == inspect["document"], "Inspection changed the execution plan")
    run(sample, sys.executable, "Viewer/build.py", "Plans/Latency.inspect.json", "-o", "rebuilt.html")
    check((sample / "rebuilt.html").read_bytes() == (sample / "Plans/Latency.html").read_bytes(),
          "Rebuilt viewer differs from preview")
    check(json.loads(run(sample, *runner, "author"))["exports"][0] == plan["exports"][1], "Pause drift")
    stock = run(sample, "dotnet", "run", "-c", "Release", "--project", "Stock", "--", "--json")
    traces = [json.loads(line) for line in stock.splitlines() if line.startswith("{")]
    check([(row["available"], row["waves"]) for row in traces] == [
        (8, [["basket", "shelf"]]), (13, [["basket", "shelf"], ["overflow"]]),
        (8, [["shelf"], ["basket"], ["overflow"]])], stock)
    check([[e["phase"] for e in row["events"]] for row in traces] ==
          [["start", "start", "ok", "ok"], ["start", "start", "ok", "ok", "start", "ok"],
           ["start", "ok"] * 3], stock)
    typed = run(sample, "dotnet", "run", "-c", "Release", "--project", "Typed/Consumer")
    check("consumer checks passed" in typed and "Approved 375 cents" in typed, typed)
    for name, schema in (("Delivery", "adapter"), ("Pickup", "pickup")):
        run(sample, "dotnet", tool / "Generator.dll", "verify", "Typed/lib/api.json",
            f"Typed/Delivery/{schema}.json", f"Typed/Consumer/{name}.g.cs")
    discounts = sample / "Rules/Discounts.msf"
    original_discount = discounts.read_bytes()
    discounts.write_bytes(original_discount.replace(b"int CasePrice", b"int WrongName"))
    error = run(sample, "dotnet", "build", "-c", "Release", "Host", expect=1)
    check("Orders.msf" in error and "CasePrice" in error, error)
    discounts.write_bytes(original_discount)
    scan = json.loads(run(sample, "dotnet", tool / "Monad.ClrDiscovery.dll", "scan", "Compiled/Monad.Runtime.dll"))
    check(any(m["compatible"] for m in scan["methods"]), "No candidate callbacks")
    rule = sample / "Rules/Orders.msf"
    original = rule.read_bytes()
    times = rule.stat()
    rule.write_bytes(original.replace(b"subtotal < 5000", b"subtotal < 6000"))
    os.utime(rule, ns=(times.st_atime_ns, times.st_mtime_ns))
    changed = run(sample, *project, "--", "fixtures/orders.csv")
    check("15374 cents" in changed, changed)
    check(callbacks() == [paid] * 4, "Changed policy did not change delivery calls")
    rule.write_bytes(original.replace(b"FetchQuote(sku, quantity)", b"FetchQuote(sku, sku)"))
    error = run(sample, "dotnet", "build", "-c", "Release", "Host", expect=1)
    check("MS5108" in error, error)
    rule.write_bytes(original)
    target = work / "standalone"
    run(sample, "dotnet", "publish", "-c", "Release", "Host", "-o", target)
    for name, source in NOTICES.items():
        check((target / name).read_bytes() == source.read_bytes(), f"Incorrect published notice: {name}")
    check(not list(target.glob("Monad.Compiler*")), "Compiler leaked into deployed app")
    check((target / "Grocery.dll").read_bytes() == (sample / "Compiled/Grocery.dll").read_bytes(),
          "Rebuilt library differs from included DLL")
    sample.rename(work / "moved")
    check("14475 cents" in run(target, "dotnet", "Preview.dll"), "Relocated consumer failed")


if __name__ == "__main__":
    TEMP.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=TEMP) as folder:
        work = Path(folder)
        archive = pack(work)
        verify(archive, work)
        archive.replace(TEMP / archive.name)
        (work / "Conversation.html").replace(TEMP / "Conversation.html")
        print("PASS offline preview, ordered stream, instance groups, dialogue, independent plans, stock admission, typed adapters, cross-file edit, mixed rows, metadata, preserved-time edit, bad types, repair and publish")
        print(TEMP / archive.name)
