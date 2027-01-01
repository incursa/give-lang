# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build from a pinned library, test each deployment and its framing against an independent oracle."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
GIVE = ROOT / "give"
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
APP_NAME = "GiveApp.exe" if os.name == "nt" else "GiveApp"
SOURCES = ROOT / "examples/periods"
MAX_TICK = 3_155_378_975_999_999_999


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def cases():
    rng = random.Random(681)
    for sample in [(2, 12, 5, 14), (0, 1, 1, 2), (0, MAX_TICK, 0, MAX_TICK),
                   (0, MAX_TICK + 1, 5, 7), (-1, 1, 2, 4), (1, 1, 1, 1)] + [
                       tuple(rng.randrange(500) for _ in range(4)) for _ in range(256)]:
        a, b, c, d = sample
        result = f"0,{max(0, min(b, d) - max(a, c))}" if 0 <= a <= b <= MAX_TICK and 0 <= c <= d <= MAX_TICK else "4,0"
        yield ",".join(map(str, sample)), result
    for invalid in ["", "x", "1,2,3", "0,0,0,0,0", "1,9,1,9\0", "1,9,1,9223372036854775808",
                    "1,9,1,9 ", ",".join("0" for _ in range(65)), "1" * 8200, "1,8,9,"]:
        yield invalid, "5,0"
    yield "+1,010,2,9", "0,7"


def quote_cases():
    # Keep the fee in i32 before widening. Integer division truncates toward
    # zero and the signed shift propagates the sign. Avoid host float rounding.
    def expected(approved, amount, divisor, shift):
        if approved not in (0, 1) or any(not -(2**31) <= n < 2**31 for n in (amount, shift)):
            return "5,0"
        if not approved:
            return "0,-1"
        if amount < 0:
            return "4,0"
        price = amount + 5
        if price >= 2**31:
            return "1,0"
        if not divisor:
            return "2,0"
        if not 0 <= shift < 64:
            return "3,0"
        share = (price // abs(divisor)) * (-1 if divisor < 0 else 1)
        return f"0,{share >> shift}"

    for approved in (0, 1):
        for amount in (-(2**31), -1, 0, 100, 2**31 - 6, 2**31 - 5, 2**31 - 1):
            for divisor in (-(2**63), -2, -1, 0, 1, 3, 2**63 - 1):
                for shift in (-1, 0, 1, 31, 32, 63, 64):
                    row = (approved, amount, divisor, shift)
                    yield ",".join(map(str, row)), expected(*row)
    # Type and framing checks precede the guard. A dormant calculation
    # cannot make a malformed transport value a valid invocation.
    for invalid in ("2,100,1,0", "-1,100,1,0", "0,2147483648,0,64", "0,0,1,-2147483649",
                    "0,0,-9223372036854775809,0", "1,100,1,0\x00", "1,100,1,0 ", "1,١٠٠,1,0"):
        yield invalid, "5,0"
    tail = "1,100,1,0"
    yield tail.zfill(2048), "0,105"
    yield tail.zfill(2049), "5,0"
    yield "0" * 16384, "5,0"
    yield tail, "0,105"


def run(*args, data=b"", env=None):
    if sys.platform == "win32" and args[0] == GIVE:
        args = ("sh", GIVE.as_posix(), *args[1:])
    return subprocess.run(args, input=data, env=env, cwd=ROOT, check=True, timeout=240, stdout=subprocess.PIPE).stdout


def deploy(folder, plan, rows, leaves, native, schema="give.numeric.v1", *, batch_host=None):
    raw, expected = zip(*rows)
    payload = "\r\n".join(raw).encode()

    def verify(*cmd, portable=False):
        env = dict(os.environ, DOTNET_EnableHWIntrinsic="0") if portable else None
        lines = run(*cmd, data=payload, env=env).decode().splitlines()
        mode = " with hardware intrinsics disabled" if portable else ""
        require(lines == list(expected), f"{cmd}{mode} produced {len(lines)} rows, mismatches " +
                str([(n, a, b) for n, (a, b) in enumerate(zip(expected, lines)) if a != b][:4]))

    # Ordinary end-to-end checks exercise the public launcher. The bulk
    # inventory has already built both tools once for this checkout.
    if batch_host is None:
        verify(GIVE, "batch", plan)
        publisher = (GIVE, "publish")
    else:
        verify("dotnet", batch_host, plan)
        publisher = (sys.executable, "-IB", Path(__file__).resolve().with_name("publish.py"))
    manifests = []
    for target in (["jit", "wasm", "aot"] if native else ["jit", "wasm"]):
        out = folder / target
        run(*publisher, plan, target, out)
        manifest = json.loads((out / "api.json").read_bytes())
        require(manifest["schema"] == schema and manifest["leaves"] == leaves,
                "Unexpected numeric transport")
        require(manifest["planSha256"] == sha256(plan.read_bytes()).hexdigest(), "Unpinned program")
        require(not list(out.glob("Monad.*")), "Research assemblies in production host")
        manifests.append(manifest)
        if target == "wasm":
            require(manifest["wasmSha256"] == sha256((out / "GiveNumeric.wasm").read_bytes()).hexdigest(),
                    "Installed Wasm differs from manifest")
            verify("node", out / "run.cjs")
        else:
            if target == "jit":
                require(manifest["assemblySha256"] == sha256((out / "GiveNumeric.dll").read_bytes()).hexdigest(),
                        "Installed CIL differs from manifest")
            app = out / APP_NAME
            verify(app)
            if target == "jit":
                # The runtime reads its hardware settings at process startup.
                verify(app, portable=True)
    require(all(m == manifests[0] for m in manifests), "Compiler inputs differ across deployments")
    print("PASS", len(expected), plan.stem, "rows per run, checked/JIT/portable JIT/Wasm" + ("/AOT" if native else ""),
          "stable API and artifact hashes")


def primitives(folder, native):
    import primitives as probes

    def compile_source(name, body, rows, leaves, output):
        path = folder / (name + ".gv")
        path.write_text("namespace Probe;\n" + body)
        project = path.with_suffix(".gv.json")
        project.write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
        plan = path.with_suffix(".json")
        plan.write_bytes(run("dotnet", LIB, "project-plan", project))
        report = json.loads(run("dotnet", LIB, "explain-plan", plan))
        require(report["api"]["schema"] == "give.numeric.v2" and report["api"]["output"] == output
                and report["numeric"]["primitiveChecks"], f"Missing typed deployment for {name}")
        deploy(folder / name, plan, rows, leaves, native, "give.numeric.v2")

    toggle = Path(__file__).resolve().parent / "examples/Toggle.gv"
    require(b"6 cases" in run(GIVE, "test", toggle), "Typed toggle tests")
    probes.words(compile_source)
    probes.conversions(compile_source)
    probes.nested(compile_source)
    probes.shuffles(folder, ROOT / "examples/fastid", LIB, run, deploy, require, native)


def restock_cases():
    # A skipped delivery never demands approval or the per-store share.
    def result(days, closed, holiday, stock, stores, approved):
        for day in range(days):
            if day == closed:
                break
            if day == holiday:
                continue
            if not approved:
                return "4,0"
            if stores == 0:
                return "2,0"
            stock += (120 // abs(stores)) * (1 if stores > 0 else -1)
            if not -(2**31) <= stock < 2**31:
                return "1,0"
        return f"0,{stock}"

    for days, closed, holiday in [(-1, 2, 0), (0, -1, -1), (1, -1, 0), (2, -1, 0),
                                  (6, 4, 1), (7, 4, 4), (3, 0, 0), (8, -1, 2),
                                  (2**31 - 1, 0, -1), (2**31 - 1, 1, 0), (2**31 - 1, 2, 1)]:
        for start in (-2**31, -8, 0, 10, 2**31 - 48, 2**31 - 1):
            for stores in (-2, 0, 3, 4, 130):
                for approved in (0, 1):
                    row = (days, closed, holiday, start, stores, approved)
                    yield ",".join(map(str, row)), result(*row)
    yield "0,0,0,12,0,2", "5,0"
    yield "0,0,0,12,2147483648,0", "5,0"
    yield "6,4,1,10,3,1", "0,130"


def dispatch_cases():
    # The third column is the exact number of step entries in the typed
    # reader. A missing value means validation must fail before opening it.
    cases = [
        ("4,1,342,9,1", "0,152", 4),
        ("2,1,-19,4,2", "0,-8", 2),
        ("2147483647,0,9,0,3", "0,0", 1),
        ("-2147483648,1,9,0,4", "0,0", 0),
        ("0,1,9,0,0", "0,0", 0),
        ("0,0,0,0,-1", "4,0", None),
        ("1,1,9,0,-1", "4,0", None),
        ("1,1,9,0,1", "2,0", 1),
        ("3,1,9223372036854775807,1,7", "1,0", 2),
        ("1,1,-9223372036854775808,-1,7", "1,0", 1),
        ("1,1,-9223372036854775808,1,7", "0,-9223372036854775808", 1),
        ("2,1,-9223372036854775808,2,7", "0,-9223372036854775808", 2),
        ("1,1,9223372036854775807,1,7", "0,9223372036854775807", 1),
        ("0,2,9,0,1", "5,0", None),
        ("0,0,9,2147483648,-1", "5,0", None),
        ("0,0,9,0", "5,0", None),
        ("5,1,9007199254740993,1,5", "0,45035996273704965", 5),
    ]
    return cases


def duty_cases():
    # Python computes the number of eligible days with unbounded integers.
    # The Give source advances a signed cursor without subtracting the endpoints.
    lo, hi = -(2**31), 2**31-1
    for first in (lo, -9, -1, 0, 2, 5, hi-7, hi-1, hi):
        for until in (lo, -1, 0, 3, 9, hi):
            for holiday in (first, min(hi, first+6), until):
                worked = min(7, max(0, until-first))
                if first <= holiday < first+worked:
                    worked -= 1
                for opening in (0, hi-20, lo+20):
                    for workers in (-7, 0, 3, 121):
                        row = f"{first},{until},{holiday},{opening},{workers}"
                        if worked and not workers:
                            yield row, "2,0"
                            continue
                        daily = (120 // abs(workers)) * (-1 if workers < 0 else 1) if workers else 0
                        result = opening + worked*daily
                        yield row, f"0,{result}" if lo <= result <= hi else "1,0"


def rental_cases():
    lo, hi = -(2**31), 2**31-1

    def divide(n, d):
        return (-1 if (n < 0) != (d < 0) else 1) * (abs(n) // abs(d))

    def invoice(days, balance, fee, shares):
        for _ in range(days):
            balance += divide(balance, 100)
            if not lo <= balance <= hi:
                return "1,0"
            if not shares:
                return "2,0"
            share = divide(fee, shares)
            balance += share
            if not lo <= share <= hi or not lo <= balance <= hi:
                return "1,0"
        return f"0,{balance}"

    for days in (lo, -1, 0, 1, 2, 3, 9, 39):
        for opening in (lo, -150, 0, 80, 1000, hi):
            for fee in (lo, -21, 0, 120, hi):
                for shares in (-3, -1, 0, 1, 3):
                    yield f"{days},{opening},{fee},{shares}", invoice(days, opening, fee, shares)


def packing_cases():
    # Pair the two intact subranges separately. Python integers let this
    # oracle measure an aisle with 4,294,967,295 stations directly.
    lo, hi = -(2**31), 2**31 - 1
    for first in (lo, -15, -1, 0, 4, hi-17, hi-1, hi):
        for until in (lo, -1, 0, 7, 18, hi):
            for gap in (first, min(hi, first+1), min(hi, first+14), until):
                length = max(0, until-first)
                if first <= gap < until:
                    groups = (gap-first+1)//2 + (until-gap)//2
                else:
                    groups = (length+1)//2
                for opening in (0, hi-30, lo+30):
                    for workers in (-7, 0, 3, 121):
                        row = f"{first},{until},{gap},{opening},{workers}"
                        if groups and not workers:
                            yield row, "2,0"
                            continue
                        cost = (120 // abs(workers)) * (-1 if workers < 0 else 1) if workers else 0
                        result = opening + min(8, groups)*cost
                        yield row, f"0,{result}" if lo <= result <= hi else "1,0"


def counted_loops(folder, native):
    learn = ROOT / "examples/learn"
    restock = Path(__file__).resolve().parent / "examples/Restock.gv"
    dispatch = restock.parent / "Dispatch.gv"
    rental = restock.parent / "Rental.gv"
    require(b"10 cases" in run(GIVE, "test", rental), "Rental source cases")
    duty = restock.parent / "Duty.gv"
    packing = restock.parent / "Packing.gv"
    require(b"9 cases" in run(GIVE, "test", packing), "Packing source cases")
    require(b"8 cases" in run(GIVE, "test", duty), "Duty source cases")
    require(b"8 cases" in run(GIVE, "test", restock), "Restock source cases")
    require(b"9 cases" in run(GIVE, "test", dispatch), "Dispatch source cases")
    # Preserve the exact plans that previously stopped at GV3010. The default
    # plan command includes the trailing line ending in the deployment pin.
    pins = {"Savings": "82f7a1e81e759dd0dd40a28c652010c1e2d1e950c341c9fd5f85e11e39157680",
            "Orders": "faada4166692871f04a088918b336447bfacffc72028d4405e6f243007dc4802"}
    common = [-(2**31), -1, 0, *range(1, 33), 64, 100]
    invalid = [("-2147483649", "5,0"), ("2147483648", "5,0"), ("0,1", "5,0"), ("0", "0,0")]
    savings = [(str(n), f"0,{5 * max(n, 0)}") for n in common + [65535, 65536, 65537, 1000000]]
    orders = [(str(n), f"0,{5 * (n * (n + 1) // 2 - 1) if n > 0 else 0}") for n in common]
    freight = [(str(n), f"0,{4*n+3 if n > 0 else 0}") for n in common]
    for project, rows, leaves, back_edges in [
        (learn / "Savings.gv", savings + invalid, ["int"], 1),
        (learn / "Orders.gv", orders + invalid, ["int"], 2),
        (learn / "Freight.gv", freight + invalid, ["int"], 1),
        (duty, list(duty_cases()), ["int"] * 5, 1),
        (rental, list(rental_cases()), ["int"] * 4, 1),
        (packing, list(packing_cases()), ["int"] * 5, 1),
        (restock, list(restock_cases()), ["int"] * 5 + ["bool"], 1),
        (dispatch, [row[:2] for row in dispatch_cases()], ["int", "bool", "long", "int", "int"], 1)
    ]:
        plan = folder / (project.stem + ".json")
        plan.write_bytes(run(GIVE, "plan", project))
        if project.stem in pins:
            require(sha256(plan.read_bytes()).hexdigest() == pins[project.stem], "Changed source plan " + project.stem)
        report = json.loads(run(GIVE, "explain-plan", plan))
        numeric = report["numeric"]
        iterations = numeric["iteration"]
        require(iterations["backEdges"] == back_edges and iterations["policy"] == "checked-counted"
                and len(iterations["sites"]) == back_edges and numeric["checks"]
                and not any(check["proven"] for check in numeric["checks"]), "Incorrect checked loop policy")
        step_map = {f["name"]: f["plan"]["steps"] for f in json.loads(plan.read_bytes())["body"]["exports"]}
        for site in iterations["sites"]:
            mapped = site["stepSlots"]
            prefix = 3 if project in (duty, packing, rental) else 2
            if project == packing:
                require(site["start"] == 2 and site["bound"] == mapped[2] == 3 and
                        site["stateFields"] == [0, 1], "Lost cursor or crate accumulator")
            if project == duty:
                require(site["start"] == 2 and site["bound"] == mapped[2] == 3 and site["seed"] == 5,
                        "Explicit start, end or seed was misreported")
            require(len(mapped) == len(step_map[site["step"]]) and
                    mapped[prefix:prefix+len(site["captures"])] == site["captures"],
                    "Missing step or capture identities")
        if project == rental:
            independent = run("node", rental.parent / "rental.cjs", plan, data=json.dumps(rows).encode())
            require(independent.startswith(b"PASS independent JS rental"), "Missing tail call check")
            print(independent.decode().strip())
        if project == duty:
            independent = run("node", duty.parent / "duty.cjs", plan, data=json.dumps(rows).encode())
            require(independent.startswith(b"PASS independent JS duty"), "Missing signed cursor check")
            print(independent.decode().strip())
        if project == packing:
            independent = run("node", packing.parent / "packing.cjs", plan, data=json.dumps(rows).encode())
            require(independent.startswith(b"PASS independent JS packing"), "Missing two-field cursor check")
            print(independent.decode().strip())
        if project == dispatch:
            independent = run("node", dispatch.parent / "dispatch.cjs", plan, data=json.dumps(dispatch_cases()).encode())
            require(independent.startswith(b"PASS independent JS dispatch"), "Missing independent dispatch check")
            print(independent.decode().strip())
        if project == restock:
            site = iterations["sites"][0]
            reset, ready = set(site["reset"]), set(numeric["readySlots"])
            require(reset and reset <= ready and set(site["captures"]) & (ready - reset),
                    "Visit-local flags must reset independently of the captured share")
        deploy(folder / project.stem, plan, rows, leaves, native)
        require(json.loads((folder / project.stem / "jit/api.json").read_bytes()) == report["api"],
                "Deployed loop differs from inspection")
    print("PASS numeric loop inspection, visit-local resets, equal source and deployment pins")


def scalar_size_rules(folder, prior):
    # Padding is outside the body. Both readers must use the original byte
    # count and the declared version, even when every actual operation is tiny.
    host = ROOT / "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll"
    padded = folder / "sized.json"
    for plan, size, row, answer in [
        (prior, 1 << 20, b"1,100,1,0\n", b"0,105"),
        (folder / "Savings.json", (1 << 20) + 1, b"3\n", b"0,15"),
        (folder / "Orders.json", 16 << 20, b"3\n", b"0,25")
    ]:
        raw = plan.read_bytes().ljust(size)
        padded.write_bytes(raw)
        require(run("dotnet", host, padded, data=row).strip() == answer, "scalar reader size")
        require(json.loads(run("dotnet", LIB, "explain-plan", padded))["api"]["planSha256"] ==
                sha256(raw).hexdigest(), "inspection changed exact source bytes")
    for plan, size, failure in [(prior, 1 << 20, b"1 MiB"), (folder / "Savings.json", 16 << 20, b"16 MiB")]:
        padded.write_bytes(plan.read_bytes().ljust(size+1))
        result = subprocess.run(["dotnet", host, padded], input=b"3\n", cwd=ROOT, capture_output=True, timeout=30)
        require(result.returncode == 1 and not result.stdout and failure in result.stderr, "missing scalar size refusal")
    print("PASS checked batch and compiler accept current loop documents above 1 MiB, retain both size limits")


def byte_tables(folder, native):
    source = Path(__file__).resolve().parent / "examples/Fares.gv"
    plan = folder / "fares.json"
    plan.write_bytes(run("dotnet", LIB, "project-plan", source))
    report = json.loads(run("dotnet", LIB, "explain-plan", plan))
    require(report["numeric"]["tableReads"] > 0, "Missing private table loads")
    require(b"11 cases" in run(GIVE, "test", source), "Fare table examples")
    rows = []
    for express, table in enumerate(([10,0,5,30],[30,40,100])):
        for zone in [-(2**31),-1,0,1,2,3,4,2**31-1]:
            for count in [-(2**31),-1,0,1,2,9]:
                for query in [0,1,2]:
                    if query == 1:
                        result = f"0,{len(table)-1}"
                    elif query == 2:
                        result = f"0,{table[zone]}" if 0 <= zone < len(table) else "5,0"
                    elif count == 0:
                        result = "0,0"
                    elif count < 0:
                        result = "4,0"
                    elif 0 <= zone < len(table)-1:
                        result = f"0,{table[0] + count*table[zone+1]}"
                    else:
                        result = "3,0"
                    rows.append((f"{express},{zone},{count},{query}", result))
    rows.append(("2,0,0,0", "5,0"))
    deploy(folder / "fares", plan, rows, ["bool","int","int","int"], native)


def check(folder, native=False):
    module, plan = folder / "time.json", folder / "period.json"
    module.write_bytes(run(GIVE, "pack", "Incursa.Time", SOURCES / "Instants.gv", SOURCES / "Periods.gv"))
    pin = sha256(module.read_bytes()).hexdigest()
    plan.write_bytes(run(GIVE, "link", module, pin, SOURCES / "Intersection.gv"))
    period = list(cases())
    deploy(folder, plan, period, ["long"] * 4, native)

    quote = Path(__file__).resolve().parent / "examples/Quote.gv"
    quote_plan = folder / "quote.json"
    quote_plan.write_bytes(run(GIVE, "plan", quote))
    require(b"8 cases" in run(GIVE, "test", quote), "Checked quote tests")
    rows = list(quote_cases())
    require({r[1][0] for r in rows} == set("012345"), "Missing failure status")
    deploy(folder / "quote", quote_plan, rows, ["bool", "int", "long", "int"], native)
    independent = run("node", quote.parent / "check.cjs", quote_plan, data=json.dumps(rows).encode())
    require(independent.startswith(b"PASS independent JS quote"), "Missing independent quote check")
    print(independent.decode().strip())

    unsupported = folder / "text.json"
    unsupported.write_bytes(run("dotnet", LIB, "project-plan", ROOT / "examples/unified/Label.gv"))
    for source, path in [(unsupported, folder / "bad"), (plan, folder / "jit")]:
        result = subprocess.run(["dotnet", LIB, "compile-plan", "--target", "cil,wasm", source, path],
                                capture_output=True, timeout=30, cwd=ROOT)
        require(result.returncode == 1 and not result.stdout, "Expected rejection")
        if source == unsupported:
            require(b"GV3010" in result.stderr and not path.exists(), "Missing capability diagnostic")
    # A failed second build must leave the first deployment runnable.
    raw, expected = zip(*period)
    replay = run(folder / "jit" / APP_NAME, data="\n".join(raw).encode()).decode().splitlines()
    require(replay == list(expected), "Existing deployment changed on rejection")
    print("PASS deployment rejections and recovery")
    counted_loops(folder, native)
    primitives(folder, native)
    byte_tables(folder, native)
    scalar_size_rules(folder, quote_plan)


if __name__ == "__main__":
    cli = argparse.ArgumentParser()
    cli.add_argument("--aot", action="store_true")
    options = cli.parse_args()
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="give deployment ", dir=ROOT / "tmp") as temp:
        check(Path(temp), options.aot)
