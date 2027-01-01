"""Build pinned BOTS and time verified reference processes or run an OMPT audit."""
import argparse
import hashlib
import io
import json
import os
import platform
import random
import re
import statistics
import subprocess
import sys
import tarfile
import tempfile
import time
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT = HERE.parents[1] / "tmp" / "bots"
PIN = "2607a695128727a3f6c98754367705443663136d"
URL = f"https://codeload.github.com/bsc-pm/bots/tar.gz/{PIN}"
SHA = "7bac494ad5d284adcb486a43a322eb3533d5cc7e0f24295c8cd5caa3ba76742d"
KERNELS = ("sort", "nqueens")
MODELS = ("serial", "omp-tasks")
MAC = sys.platform == "darwin"


def source():
    archive = OUT / f"{PIN}.tar.gz"
    data = (archive.read_bytes() if archive.exists() else
            subprocess.check_output(["curl", "-fsSL", "--retry", "2", "--max-time", "90", URL]))
    if hashlib.sha256(data).hexdigest() != SHA:
        raise ValueError(f"BOTS archive digest differs from pin at {URL}")
    if not archive.exists():
        archive.write_bytes(data)
    src = OUT / "src"
    files = ["LICENSE", "common/bots.h", "common/bots_main.h", "common/bots_main.c",
             "common/bots_common.h", "common/bots_common.c"]
    for model in MODELS:
        files.append(f"common/{model}-app.h")
        for kernel in KERNELS:
            files.extend([f"{model}/{kernel}/app-desc.h", f"{model}/{kernel}/{kernel}.c"])
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as package:
        for name in files:
            target = src / name
            target.parent.mkdir(exist_ok=True, parents=True)
            target.write_bytes(package.extractfile(f"bots-{PIN}/{name}").read())
    return src


def build(src, audit):
    cc = os.environ.get("CC", "clang")
    prefix = os.environ.get("LIBOMP_PREFIX")
    if MAC and not prefix:
        prefix = subprocess.check_output(["brew", "--prefix", "libomp"], text=True).strip()
    omp = ["-Xpreprocessor", "-fopenmp"] if MAC else ["-fopenmp"]
    if prefix:
        omp += [f"-I{prefix}/include", f"-L{prefix}/lib", f"-Wl,-rpath,{prefix}/lib"]
    commands = []
    for kernel in KERNELS:
        for model in MODELS:
            path = f"{model}/{kernel}"
            flags = ["-std=gnu11", "-O3", "-Icommon", "-I" + path]
            if model == "omp-tasks":
                flags += omp
                if kernel == "nqueens":
                    flags.append("-DMANUAL_CUTOFF")
            entry = os.path.relpath(HERE / "probe.c", src) if audit else "common/bots_main.c"
            cmd = [cc, *flags, entry, "common/bots_common.c", f"{path}/{kernel}.c"]
            if model == "omp-tasks" and MAC:
                cmd.append("-lomp")
            cmd += ["-o", f"../{kernel}-{model}" + ("-probe" if audit else "")]
            subprocess.run(cmd, cwd=src, check=True)
            commands.append(cmd)
    return dict(cwd="tmp/bots/src", compiler=subprocess.check_output([cc, "--version"], text=True).splitlines()[0],
                commands=commands, libomp_prefix_version=Path(prefix).resolve().name if prefix else None)


@dataclass(frozen=True)
class Case:
    kernel: str
    size: int
    cutoff: int
    threads: int  # zero denotes the separate serial implementation

    @property
    def model(self):
        return "omp-tasks" if self.threads else "serial"

    def command(self, audit):
        cmd = [f"{self.kernel}-{self.model}" + ("-probe" if audit else ""),
               "-c", "-v", "0", "-o", "0" if audit else "4", "-n", str(self.size)]
        if self.kernel == "sort":
            cmd += ["-a", str(self.cutoff), "-b", "20", "-y", str(self.cutoff)]
        elif self.threads:
            cmd += ["-x", str(self.cutoff)]
        return cmd

    def env(self, audit):
        return dict(OMP_NUM_THREADS=str(self.threads or 1), OMP_DYNAMIC="FALSE",
                    OMP_THREAD_LIMIT=str(self.threads or 1), OMP_MAX_ACTIVE_LEVELS="1",
                    OMP_TOOL="enabled" if audit else "disabled", LC_ALL="C")

    def parse(self, output):
        fields = output.strip().split(";")
        sort = self.kernel == "sort"
        params = f"N={self.size}" + (f":Q={self.cutoff}:I=20:M={self.cutoff}" if sort else "")
        cutoff = f"manual ({self.cutoff})" if self.threads and not sort else "none"
        expected = ["Sort" if sort else "N Queens", params,
                    "OpenMP (using tasks)" if self.threads else "Serial",
                    cutoff, str(self.threads or 1), "successful"]
        if (len(fields) != 12 or fields[:6] != expected or
                fields[7:] != ["n/a", "n/a", "0.00", "0.00", ""] or
                not re.fullmatch(r"[0-9]+\.[0-9]{6}", fields[6])):
            raise ValueError(f"Unexpected BOTS verification row {output!r}")
        micros = int(fields[6].replace(".", ""))
        if micros <= 0:
            raise ValueError("Nonpositive kernel timing")
        return micros


def cases(threads, audit):
    for cutoff in (2048, 8192):
        for t in (0, *threads):
            yield Case("sort", 1 << 20, cutoff, t)
    yield Case("nqueens", 12, 0, 0)
    for cutoff in (1, 3, 4):
        for t in threads:
            yield Case("nqueens", 12, cutoff, t)
    if audit:
        for t in (0, max(threads)):
            for size in (2048, 2049, 8195, 65537):
                yield Case("sort", size, 2048, t)
            for size in (1, 2, 3, 4, 8):
                yield Case("nqueens", size, 3 if t else 0, t)
        yield Case("nqueens", 8, 0, max(threads))


def environment(case, audit):
    # Avoid inherited runtime controls silently changing the requested experiment.
    env = {k: v for k, v in os.environ.items() if not k.startswith(("OMP_", "KMP_", "GOMP_"))}
    return env | case.env(audit)


def sample(case):
    cmd = case.command(False)
    env = environment(case, False)
    binary = str(OUT / cmd[0])
    with tempfile.TemporaryFile(dir=OUT) as stream:
        actions = [(os.POSIX_SPAWN_DUP2, stream.fileno(), 1)]
        start = time.perf_counter_ns()
        pid = os.posix_spawn(binary, cmd, env, file_actions=actions)
        _, status, usage = os.wait4(pid, 0)
        elapsed = time.perf_counter_ns() - start
        if status:
            raise subprocess.CalledProcessError(os.waitstatus_to_exitcode(status), cmd)
        stream.seek(0)
        row = stream.read().decode().strip()
    return dict(A_kernel_us=case.parse(row), B_process_ns=elapsed, row=row,
                B_user_s=usage.ru_utime, B_system_s=usage.ru_stime,
                B_peak_rss_bytes=usage.ru_maxrss * (1 if MAC else 1024))


def measure(entries, repeat):
    rng = random.Random(28)
    order = list(entries)
    for round_index in range(repeat + 1):
        rng.shuffle(order)
        for index, case in enumerate(order):
            result = sample(case)
            result.update(round=round_index, position=index)
            if round_index:
                entries[case]["samples"].append(result)
            else:
                entries[case]["warmup"] = result
    for case, entry in entries.items():
        samples = entry["samples"]
        kernel = statistics.median(s["A_kernel_us"] for s in samples) / 1000
        process = statistics.median(s["B_process_ns"] for s in samples) / 1e6
        entry.update(A_median_ms=kernel, B_median_ms=process,
                     A_runs_per_s=1000 / kernel, B_runs_per_s=1000 / process)
        print(case, f"A {kernel:.3f} ms  B {process:.3f} ms")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="run independent diagnostic builds")
    cpus = os.cpu_count() or 1
    parser.add_argument("--threads", nargs="+", default=[t for t in (1, 2, 4) if t <= cpus], type=int)
    parser.add_argument("--repeat", default=5, type=int, help="measured runs after one warmup")
    args = parser.parse_args()
    if min(args.threads) < 1 or max(args.threads) > cpus or args.repeat < 1:
        parser.error("use positive counts and up to the host logical CPU count for threads")
    OUT.mkdir(exist_ok=True, parents=True)
    build_info = build(source(), args.check)
    entries = {c: dict(command=c.command(args.check), env=c.env(args.check), samples=[])
               for c in cases(args.threads, args.check)}
    cpu = (subprocess.check_output(["sysctl", "-n", "machdep.cpu.brand_string"], text=True).strip()
           if MAC else platform.processor() or platform.machine())
    report = dict(upstream=URL, revision=PIN, sha256=SHA, license="GPL-2.0-or-later",
                  started_utc=datetime.now(timezone.utc).isoformat(), build=build_info,
                  platform=platform.platform(), cpu=cpu, logical_cpus=cpus,
                  runner_sha256={f: hashlib.sha256((HERE / f).read_bytes()).hexdigest()
                                 for f in ["run.py", "audit.py", "probe.c"]},
                  python=platform.python_version(), invocation=sys.argv[1:],
                  cases=list(entries.values()))
    if args.check:
        sys.dont_write_bytecode = True
        from audit import verify
        report["rejected_controls"] = verify(entries, OUT, environment)
        name = "checks.json"
    else:
        report.update(scope="A BOTS KERNEL_CALL, B verified process including A",
                      status="exploratory, shared host, fresh processes", shuffle_seed=28)
        measure(entries, args.repeat)
        name = "evidence.json"
    with tempfile.NamedTemporaryFile(mode="w", dir=OUT, delete=False) as dest:
        json.dump(report, dest, indent=2, allow_nan=False)
    Path(dest.name).replace(OUT / name)
    print((OUT / name).relative_to(HERE.parents[1]))


if __name__ == "__main__":
    main()
