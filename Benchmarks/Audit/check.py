"""Second pass. Attack fresh reports, resealing every semantic mutation."""
import argparse
import json
from copy import deepcopy
from pathlib import Path

from audit import compare, digest, distribution, encode, load
from demo import application, run
from xorshift import replay


def seal(doc):
    doc.pop("sha256", None)
    doc["sha256"] = digest(encode(doc))


def durations(doc, ns):
    """Known artificial times for deterministic noise and ratio tests only."""
    samples = [s for s in doc["samples"] if s["phase"] == "measure"]
    for sample, n in zip(samples, ns, strict=True):
        sample.update(wall_ns=n, wall_s=n / 1e9)
        sample["units_per_s"] = doc["protocol"]["units"] / sample["wall_s"]
    for key in ("wall_s", "units_per_s"):
        doc["summary"][key] = distribution([s[key] for s in samples])
    seal(doc)


def challenge(folder):
    plan, a, b = (load(folder / f"{n}.json") for n in ("plan", "separate", "interleaved"))
    if plan["common"]["units"] != 16_000_000:
        raise AssertionError("long case substituted")
    measured = compare(plan, a, b)
    rejected = {}

    def reject(label, reason, fn):
        try:
            fn()
        except ValueError as e:
            if reason not in str(e):
                raise AssertionError(f"{label}: wrong rejection {e}") from e
            rejected[label] = str(e)
        else:
            raise AssertionError(f"{label}: accepted")

    def attack(label, path, value, reason):
        fake = deepcopy(b)
        obj = fake
        for key in path[:-1]:
            obj = obj[key]
        obj[path[-1]] = value
        if path[0] == "meta":
            fake["protocol"]["meta_sha256"] = digest(encode(fake["meta"]))
        if label != "bad_seal":
            seal(fake)
        reject(label, reason, lambda: compare(plan, a, fake))

    for label, path, value, reason in [
        ("contradictory_command", ["argv", -1], "0", "recorded command mismatch"),
        ("zero_work_counter", ["samples", 2, "counters", "updates"], 0, "counter mismatch updates"),
        ("hidden_skip", ["samples", -1, "counters", "skips"], 1, "counter mismatch skips"),
        ("phantom_task", ["samples", -1, "counters", "tasks"], 1, "counter mismatch tasks"),
        ("reused_launch", ["started_utc"], a["started_utc"], "reused launch"),
        ("bad_seal", ["status_note"], "changed", "report seal"),
        ("synthetic_as_upstream", ["meta", "data_origin"], "upstream", "provenance mismatch"),
        ("substitute_binary", ["executable_sha256"], "a" * 64, "provenance mismatch"),
        ("substitute_code", ["artifacts"], {}, "provenance mismatch"),
        ("different_inputs", ["protocol", "inputs"], {}, "protocol mismatch inputs"),
        ("wrong_scope", ["protocol", "track"], "B", "protocol mismatch track"),
        ("wrong_boundary", ["meta", "boundary"], "kernel-only", "provenance mismatch"),
        ("less_work", ["samples", -1, "checked", "updates"], 1, "work or output mismatch"),
        ("wrong_answer", ["samples", -1, "checked", "result"], 0, "work or output mismatch"),
        ("wrong_warmup_result", ["samples", 0, "checked", "result"], True, "work or output mismatch"),
        ("output_substitution", ["samples", 2, "stdout_sha256"], "a" * 64, "output byte mismatch"),
        ("units_inflated", ["protocol", "units"], 999999999, "protocol mismatch units"),
        ("worker_change", ["protocol", "workers"], 2, "protocol mismatch workers"),
        ("different_machine", ["protocol", "environment", "arch"], "other", "different environment"),
        ("warmup_leak", ["samples", 0, "phase"], "measure", "phase or index"),
        ("repeated_sample", ["samples", -1, "index"], 0, "phase or index"),
        ("omitted_trial", ["samples"], b["samples"][:-1], "missing or extra samples"),
        ("wrong_time_units", ["samples", 2, "wall_ns"], 1, "wall time units"),
        ("failed_command", ["samples", -1, "exit_code"], 1, "failed sample"),
        ("false_throughput", ["samples", 2, "units_per_s"], 1, "throughput denominator"),
        ("cpu_mismatch", ["samples", 2, "cpu_s"], 45, "CPU accounting"),
        ("fake_median", ["summary", "wall_s", "median"], 1, "incorrect summary"),
        ("hidden_variance", ["summary", "wall_s", "stdev"], 10, "incorrect summary"),
        ("fabricated_speedup", ["summary", "speedup"], 100, "embedded speedup"),
    ]:
        attack(label, path, value, reason)

    # Both sides match the same wrong oracle. A direct equality check alone would pass.
    bad = deepcopy(plan)
    bad["common"]["expect_json"]["result"] ^= 1
    both = deepcopy([a, b])
    for doc in both:
        doc["protocol"]["expect_json"] = bad["common"]["expect_json"]
        for s in doc["samples"]:
            s["checked"] = bad["common"]["expect_json"]
        seal(doc)
    reject("shared_wrong_oracle", "xorshift oracle", lambda: compare(bad, *both))

    for key, value, reason in (("warmup", 0, "positive integer"), ("repeat", 2, "fewer than five")):
        bad = deepcopy(plan)
        bad["common"][key] = value
        reject("undersampled_" + key, reason, lambda: compare(bad, a, b))

    # These mutated durations are never retained as real launch measurements.
    ref, test = deepcopy([a, b])
    durations(ref, [200000000] * 7)
    durations(test, [100000000] * 7)
    if compare(plan, ref, test, 2.0)["speedup_established"]:
        raise AssertionError("a ratio alone cannot establish a win")
    reject("inflated_claim", "incorrect claimed ratio", lambda: compare(plan, ref, test, 3.0))
    durations(test, [300000000] * 7)
    reject("inverted_claim", "no observed speedup", lambda: compare(plan, ref, test, 1.5))
    durations(test, [100000000] * 6 + [195000000])
    reject("noisy_claim", "noise", lambda: compare(plan, ref, test, 2.0))
    durations(test, [195000000] * 6 + [201000000])
    reject("overlap_claim", "noise", lambda: compare(plan, ref, test, 200 / 195))

    folder_b = folder / "application"
    pb, buf, stream = (load(folder_b / f"{n}.json") for n in ("plan", "buffered", "stream"))
    whole_app = compare(pb, buf, stream)
    reject("mix_kernel_application", "protocol mismatch", lambda: compare(plan, a, stream))
    bad_app = deepcopy(stream)
    bad_app["samples"][-1]["checked"]["decoded"] -= 1
    seal(bad_app)
    reject("truncated_archive", "work or output mismatch", lambda: compare(pb, buf, bad_app))

    vectors = list(replay())
    if vectors[-1] != dict(rounds=8000000, left=2190678960, right=728102442, total=2918781402):
        raise AssertionError("long replay failed")
    return dict(status="passed", track_a=measured, track_b=whole_app, oracle_checkpoints=vectors,
                generated_negative_controls=len(rejected), rejections=rejected)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path, nargs="?", default=Path("tmp/audit"))
    parser.add_argument("--run", action="store_true", help="capture fresh tiny and long reports")
    parser.add_argument("--harness", type=Path, default=Path("Benchmarks/Harness/run.py"))
    args = parser.parse_args()
    sweep = []
    for rounds in (1, 2, 32, 1024, 65536):
        sub = args.folder / str(rounds)
        if args.run:
            run(args.harness, sub, rounds)
        plan, ref, test = (load(sub / f"{n}.json") for n in ("plan", "separate", "interleaved"))
        if plan["common"]["units"] != rounds * 2:
            raise AssertionError("sweep point substituted")
        sweep.append({"rounds_per_chain": rounds, "comparison": compare(plan, ref, test)})
    if args.run:
        run(args.harness, args.folder, 8_000_000)
        application(args.harness, args.folder / "application")
    evidence = challenge(args.folder)
    evidence["tiny_sweep"] = sweep
    print(json.dumps(evidence, indent=2, allow_nan=False))
