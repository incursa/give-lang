"""Mutate only in-memory copies. Require each failure at its intended check."""
from copy import deepcopy


def challenge(doc, validate):
    rejected = {}

    def reject(label, reason, edit):
        copy = deepcopy(doc)
        edit(copy)
        try:
            validate(copy)
        except ValueError as exc:
            if str(exc) != reason:
                raise AssertionError(f"{label}: expected {reason}, got {exc}") from exc
            rejected[label] = reason
        else:
            raise AssertionError("negative control accepted: " + label)

    def run(copy):
        return copy["runs"][0]

    def row(copy, variant="cil-window", block=0):
        return next(r for r in run(copy)["rows"] if r["variant"] == variant and r["block"] == block)

    def mutate(label, reason, target, key, change):
        def edit(copy):
            obj = target(copy)
            obj[key] = change(obj[key])
        reject(label, reason, edit)

    def increment(x):
        return x + 1

    def flip(s):
        return ("1" if s.startswith("0") else "0") + s[1:]

    def native(copy):
        return row(copy, "native")

    def managed(copy):
        return row(copy)["details"]

    mutate("wrong_revision", "protocol.reference", lambda d: d, "reference", flip)
    mutate("wrong_track", "protocol.track", lambda d: d, "track", lambda _: "A")
    mutate("wrong_seed", "protocol.seed", lambda d: d, "seed", increment)
    mutate("no_warmup", "protocol.warmup_blocks", lambda d: d, "warmup_blocks", lambda _: 0)
    mutate("warmup_leak", "row.block", lambda d: row(d, block=-1), "block", lambda _: 0)
    mutate("boolean_block", "row.block", row, "block", lambda _: False)
    mutate("missing_case", "missing or repeated case", lambda d: d, "runs", lambda a: a[1:])
    mutate("dropped_trial", "block size", run, "rows", lambda a: a[:-1])
    mutate("duplicate_launch", "row.variant", native, "variant", lambda _: "cil-window")
    mutate("reordered", "row.variant", run, "rows", lambda a: [a[1], a[0], *a[2:]])
    mutate("verification_inside", "verification boundary", lambda d: d, "verification", lambda _: "inside ROI")
    mutate("warm_claim", "timing boundary", lambda d: d, "timing", lambda _: "warmed steady state")
    mutate("wrong_adapter", "adapter_sha256.clock.c", lambda d: d["artifacts"], "clock.c", flip)
    mutate("wrong_binary", "binary_sha256.serial-roi", lambda d: d["artifacts"], "serial-roi", flip)
    if "clocks" in doc["native_build"]:
        mutate("thread_cpu", "hooks.clocks", lambda d: d["native_build"]["clocks"], "cpu_ns",
               lambda _: "CLOCK_THREAD_CPUTIME_ID")
        mutate("wrong_builder", "hooks.build_script_sha256", lambda d: d["artifacts"], "roi.py", flip)
    if any(v.startswith("aot-") for v in doc["variants"]):
        mutate("aot_binary", "AOT.native_sha256", lambda d: d["aot_build"], "native_sha256", flip)
        mutate("aot_rules", "AOT input.DedupRules.dll", lambda d: d["aot_build"]["dlls"], "DedupRules.dll", flip)
    mutate("fixture_drift", "oracle.input_sha256", run, "input_sha256", flip)
    mutate("wrong_input_size", "oracle.input_bytes", run, "input_bytes", increment)
    mutate("raw_codec", "oracle.codec", run, "codec", lambda _: "none")
    mutate("wrong_compressed_size", "oracle.output_bytes", run, "output_bytes", increment)
    mutate("single_bad_decision", "row.decisions_sha256", native, "decisions_sha256", flip)
    mutate("warmup_bad_archive", "row.output_sha256", lambda d: row(d, block=-1), "output_sha256", flip)
    mutate("false_native_budget", "row.workers", native, "workers", increment)
    mutate("no_preload", "native command", native, "argv", lambda a: [arg for arg in a if arg != "-p"])
    mutate("different_schedule", "managed command", row, "argv", lambda a: [*a[:-1], "owned"])
    mutate("unobserved_native_time", "timer.cpu_ns", lambda d: native(d)["details"], "cpu_ns", increment)
    mutate("wrong_managed_time", "timer.wall_ns", managed, "wall_ns", increment)
    mutate("float_duration", "clock nesting", native, "wall_ns", float)
    mutate("impossible_process", "clock nesting", row, "process_ns", lambda _: 0)
    mutate("negative_cpu", "clock nesting", row, "cpu_ns", lambda _: -1)
    mutate("wrong_entrypoint", "managed.track", managed, "track", lambda _: "B")
    mutate("compression_skipped", "managed.compressions", managed, "compressions", lambda n: n - 1)
    mutate("lost_duplicate", "managed.duplicates", managed, "duplicates", increment)
    mutate("window_exceeded", "peak_in_flight", managed, "peak_in_flight", lambda _: 65)
    mutate("budget_exceeded", "peak_workers", managed, "peak_workers", lambda _: 9)
    mutate("negative_counter", "counters", managed, "queued", lambda _: -1)
    mutate("window_fake_dispatch", "kernel work", managed, "dispatched_kernels", increment)
    for variant in doc["variants"]:
        if variant != "native" and not variant.endswith(("-window", "-indexed", "-partitioned")):
            mutate("lost_work_" + variant, "kernel work", lambda d: row(d, variant)["details"],
                   "inline_kernels", increment)
    for field in ("decisions_sha256", "output_sha256"):
        def shared_error(copy):
            case = run(copy)
            case[field] = flip(case[field])
            for trial in case["rows"]:
                trial[field] = case[field]
        reject("common_error_" + field, "oracle." + field, shared_error)

    # Parallel aggregate CPU can exceed elapsed time. Do not reject by that inequality alone.
    positive = deepcopy(doc)
    sample = native(positive)
    sample["cpu_ns"] = sample["details"]["cpu_ns"] = sample["wall_ns"] + 1
    validate(positive)
    return rejected
