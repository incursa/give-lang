"""Check new benchmark controls without a native SDK, timing claims or optional caches."""
import json
from pathlib import Path
import os
import tempfile

from Domain.measure import GIVE, ROOT, SOURCE, COUNT, DLL, WASM, csv, digest, rows, tool
from Service.drive import ENGINES, profile, requests, sample
from resources import require

HERE = Path(__file__).resolve().parent


def check_period(folder, module):
    # Keep today's compiler command outside the byte-pinned acquisition driver.
    plan, kernel = folder / "period.json", folder / "kernel"
    plan.write_bytes(tool(GIVE, "link", module, digest(module), SOURCE / "Intersection.gv"))
    tool(GIVE, "compile-plan", "--target", "cil,wasm", plan, kernel)
    api = json.loads((kernel / "api.json").read_bytes())
    require(api["planSha256"] == digest(plan) and api["assemblySha256"] == digest(kernel / DLL)
            and api["wasmSha256"] == digest(kernel / WASM) and api["leaves"] == ["long"] * 4,
            "Period kernel ABI or pin mismatch")

    control = folder / "handwritten"
    tool("dotnet", "build", HERE / "Domain/Handwritten", "-o", control, "-c", "Release", "-m:2", "-v:q")
    commands = []
    for library in (control, kernel):
        output = folder / ("loop-" + library.name)
        tool("dotnet", "build", HERE / "Domain/Measure", "-c", "Release", "-m:2", "-v:q",
             "-p:KernelDir=" + str(library), "--artifacts-path", folder / ("build-" + library.name), "-o", output)
        require(digest(output / DLL) == digest(library / DLL), "Wrong Period assembly")
        commands.append(["dotnet", output / "Measure.dll"])
    commands.append(["node", HERE / "Domain/measure.cjs", kernel / WASM])
    for case in ("valid", "mixed"):
        data = list(rows(case))
        require(len(data) == COUNT and sum(r[4] == 4 for r in data) == (0 if case == "valid" else COUNT // 16),
                "Wrong number of domain cases")
        path = folder / (case + ".csv")
        path.write_bytes(csv(data))
        total = sum(r[-1] for r in data) * 2 % 2**64
        expected = [sum(r[4] for r in data) * 2, total]
        for command in commands:
            result = tool(*command, path, "2", "1").decode().splitlines()
            require(len(result) == 5 and all(list(map(int, row.split(",")[-2:])) == expected
                                             for row in result[1:]), ("Invalid Period totals", command, case))
    print("PASS 4,096 labeled Period queries in the C# control, CIL and Wasm")


def check(folder):
    module = folder / "time.json"
    module.write_bytes(tool(GIVE, "pack", "Incursa.Time", SOURCE / "Instants.gv", SOURCE / "Periods.gv"))
    check_period(folder, module)
    (folder / "service.json").write_bytes(tool(GIVE, "package", "--module", module, digest(module),
                                             SOURCE / "Calendar.gv", SOURCE / "Booking.gv"))
    for project, name in ((HERE / "Service", "control"), (ROOT / "Experiments/RequestHost", "give")):
        tool("dotnet", "build", project, "-c", "Release", "-m:2", "-v:q", "-o", folder / name)
    for engine in ENGINES:
        answer = sample(folder, engine, 4, requests(16), requests(64, 16), 1000)
        require(len(answer["latencyNs"]) == len(answer["scheduleLagNs"]) == 64, "Missing completed requests")
    require(len(profile(folder)) == 189, "Missing direct checks")
    print("PASS checked, guided and handwritten service hosts, matched publication and direct entry checks")


if __name__ == "__main__":
    os.chdir(ROOT)
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="preview-controls-") as directory:
        check(Path(directory))
