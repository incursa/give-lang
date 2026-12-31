"""Seven asynchronous service cases. Check callbacks and results with independent traces."""
import os
from pathlib import Path
import struct
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent / name) for name in ("ServiceFollowup", "MatchedMore", "MatchedNext")]
import model
import run

CASES = ("quote-skip", "quote-ready", "quote-held", "directory-cached", "directory-held",
         "balance-cached", "balance-held")
N = 2048
IDS = struct.pack("<2048i", *range(1, N + 1))
INPUT = "extra/Flows-directory-cached.bin"
HOLD = Path(os.environ.get("GIVE_LAB_HOLD", "/private/tmp/give-next.MXkuG1tV/HOLD"))


def oracle(mode):
    run.require(mode in CASES, "unknown case")
    if not mode.startswith("quote-"):
        case, = [case for case in model.cases() if case.name == mode]
        run.require(case.data == IDS, "changed stream")
        result, trace = model.oracle(case)
        prefix = f"ok|{N}|"
        run.require(result.startswith(prefix), result)
        return result[len(prefix):], trace
    events = []
    digest = model.OFFSET

    def event(tag, n):
        nonlocal digest
        events.append(f"{tag}{n}")
        digest = ((digest ^ ord(tag)) * model.PRIME ^ (n % 2**32)) * model.PRIME % 2**64

    admit, held = mode != "quote-skip", mode == "quote-held"
    for i in range(1, N + 1):
        event("A", i)
        event("a", int(admit))
        receipt = -1
        if admit:
            event("B", i)
            if held:
                event("R", 2)
            factor = 10 + i % 19
            event("b", factor)
            amount = 12000 // factor + i
            event("C", amount)
            receipt = amount + 7
            event("c", receipt)
        event("O", receipt)
    return f"{N}|{N*admit}|{N*admit}|{N*held}|{N}|{digest}", ",".join(events)


def launch(work, phase, mode, runtime, arm):
    run.require(phase in ("check", "measure") and mode in CASES and runtime in run.RUNTIMES
                and arm in run.ARMS, "bad launch")
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("DOTNET_", "COMPLUS_", "DYLD_"))}
    env.update(run.CONTROLS, TMPDIR=str(work / "temp") + "/")
    return subprocess.run([work / "latency" / runtime / "Latency", phase, arm, work / INPUT, mode],
                          cwd=work, env=env, text=True, capture_output=True, timeout=45)


def header(runtime):
    return f"10.0.16|{runtime == 'jit'}|1"


def check(work):
    run.require((work / INPUT).read_bytes() == IDS, "changed input")
    for mode in CASES:
        result, trace = oracle(mode)
        for runtime in run.RUNTIMES:
            for arm in run.ARMS:
                run.require(not HOLD.exists(), "HOLD")
                proc = launch(work, "check", mode, runtime, arm)
                run.require(proc.returncode == 0 and proc.stderr == "" and
                            proc.stdout.splitlines() == [header(runtime), result, trace, run.sha(IDS)],
                            (mode, runtime, arm, proc.stderr[:600], proc.stdout[:120]))
        print("PASS JIT and AOT both", mode, result, run.sha(trace.encode()), flush=True)


if __name__ == "__main__":
    for folder in sys.argv[1:]:
        check(Path(folder).resolve())
