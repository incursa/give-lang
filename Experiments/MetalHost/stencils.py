# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare one Give pixel pipeline against its separate passes and integer references."""
import base64
import json
import random
import runpy
import statistics
import sys
import tempfile
from pathlib import Path

loops = runpy.run_path(str(Path(__file__).with_name("loops.py")))
command, PROGRAMS = loops["command"], loops["PROGRAMS"]

SOURCE = (PROGRAMS / "Edges.gv").read_text()


def example(folder, pitch, expression="Edges(Blur(pixels))"):
    path = folder / "Camera.gv"
    path.write_text(SOURCE.replace("Width = 1024", f"Width = {pitch}")
                    .replace("Edges(Blur(pixels))", expression))
    return path


def reference(data, w):
    def interior():
        for p in range(w+1, len(data)-w-1):
            if 0 < p % w < w-1:
                yield p

    # Apply separable kernels. Round only after the vertical pass.
    def horizontal(src):
        smooth = [0] * len(src)
        delta = [0] * len(src)
        for p in range(1, len(src)-1):
            smooth[p] = src[p-1]+2*src[p]+src[p+1]
            delta[p] = src[p+1]-src[p-1]
        return smooth, delta

    smooth, _ = horizontal(data)
    blurred = bytearray(len(data))
    for p in interior():
        blurred[p] = (smooth[p-w]+2*smooth[p]+smooth[p+w]+8)//16

    def edges(src):
        row, dx = horizontal(src)
        out = bytearray(len(src))
        for p in interior():
            gx = dx[p-w]+2*dx[p]+dx[p+w]
            gy = row[p+w]-row[p-w]
            out[p] = min(255, abs(gx)+abs(gy))
        return out
    return blurred, edges(blurred), edges


def check(folder):
    def compare(program, data, expected):
        r = command(folder, "compare", program, data)
        if r.stdout != "0," + base64.b64encode(expected).decode() + "\n" or "CIL and Metal matched" not in r.stderr:
            raise RuntimeError(f"Unexpected result for {len(data)} bytes")
    rng = random.Random(314159)
    cases = [(19, b""), (19, b"\xff"), (19, rng.randbytes(39)), (3, rng.randbytes(27)),
             (19, b"\xff"*361), (33, bytes(544)+b"\xff"+bytes(544)),
             (34, (bytes(17)+bytes([255])*17)*34), (127, rng.randbytes(65537)),
             (257, rng.randbytes(257*259)), (1024, rng.randbytes(1024*1024))]
    for width, data in cases:
        blurred, combined, edges = reference(data, width)
        compare(example(folder, width), data, combined)
        compare(example(folder, width, "Blur(pixels)"), data, blurred)
        compare(example(folder, width, "Edges(pixels)"), blurred, combined)
        if width == 127:
            compare(example(folder, width, "Edges(Edges(pixels))"), data, edges(edges(data)))
    # Each stage must consume the preceding rounded result. Exercise both
    # directions of buffer reuse, including an incomplete final row.
    data = rng.randbytes(65537)
    blurred, result, edges = reference(data, 127)
    expr = "Edges(Blur(pixels))"
    for count in range(3, 9):
        expr = f"Edges({expr})"
        result = edges(result)
        compare(example(folder, 127, expr), data, result)
    twice, _, _ = reference(blurred, 127)
    compare(example(folder, 127, "Edges(Blur(Blur(pixels)))"), data, edges(twice))

    # An unrelated 1-D neighborhood, without row guards or either helper.
    moving = folder / "Moving.gv"
    moving.write_text("""namespace Samples;
private int Smooth(bytes xs, int i) {
    if (i < 1) { return 0; }
    if (i >= ByteCount(xs) - 1) { return 0; }
    return (xs[i-1] + 2 * xs[i] + xs[i+1]) / 4;
}
public bytes main(bytes xs) {
    var dst = Utf8("");
    for (var i = 0; i < ByteCount(xs); i++) {
        dst = ConcatBytes(dst, Byte(Smooth(xs, i)));
    }
    return dst;
}
""")
    data = rng.randbytes(65539)
    compare(moving, data, bytes([0])+bytes((a+2*b+c)//4 for a,b,c in zip(data,data[1:],data[2:]))+bytes([0]))
    # An asymmetric change detector shares no image kernel or row shape.
    change = moving.read_text().replace("Smooth", "Change").replace("i < 1", "i < 2").replace(
        "ByteCount(xs) - 1", "ByteCount(xs) - 3").replace(
        "return (xs[i-1] + 2 * xs[i] + xs[i+1]) / 4;",
        "var delta = xs[i+3] - xs[i-2]; if (delta < 0) { return 0 - delta; } return delta;")
    moving.write_text(change)
    compare(moving, data, bytes(2)+bytes(abs(a-b) for a,b in zip(data,data[5:]))+bytes(3))
    def smooth(xs):
        out = bytearray(len(xs))
        for i in range(1, len(xs)-1):
            out[i] = (xs[i-1] + 2*xs[i] + xs[i+1])//4
        return out

    for n in (0, 1, 5, 19, 65539, 1048576):
        raw = rng.randbytes(n)
        xs = smooth(smooth(raw))
        delta = bytearray(n)
        for i in range(2, n-3):
            delta[i] = abs(xs[i+3] - xs[i-2])
        compare(PROGRAMS/"Pulse.gv", raw, smooth(delta))

    for old, new in [("i < Width + 1", "i < Width"), ("src[b + 1]", "src[b + 2]"),
                     ("2 * middle", "200 * middle"), ("+ 8) / 16", "+ 8) / 8"),
                     ("public bytes main", "public serial bytes main"),
                     ("Edges(Blur(pixels))", f"Edges({expr})")]:
        path = folder / "Bad.gv"
        path.write_text(SOURCE.replace(old, new))
        r = command(folder, "gpu", path, data, refuse=True)
        if "GV3010" not in r.stderr:
            raise RuntimeError(r.stderr)
    if "at most 8 neighborhood passes" not in r.stderr:
        raise RuntimeError(r.stderr)
    print("46 CPU/Metal/reference matches, 6 blocked unsafe or unsupported pipelines")


def bench(folder):
    sizes = [128, 256, 512, 1024]
    cases = [(w, random.Random(314159).randbytes(w*w)) for w in sizes]
    observations = []
    for trial in range(5):
        offset = trial % len(cases)
        for width, data in cases[offset:]+cases[:offset]:
            p = command(folder, "bench", example(folder, width), data)
            row = json.loads(p.stdout)
            if "separate" not in row["microseconds"] or "passes=2" not in p.stderr:
                raise RuntimeError(p.stderr)
            observations.append(dict(row, width=width, device=p.stderr.strip(), trial=trial+1))
    for w in sizes:
        rows = [r["microseconds"] for r in observations if r["width"] == w]
        med = {k: round(statistics.median(statistics.median(r[k]) for r in rows), 2) for k in rows[0]}
        print(w, med, file=sys.stderr)
    print(json.dumps(observations))


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give-stencil-") as root:
        if sys.argv[1:] == ["--bench"]:
            bench(Path(root))
        elif len(sys.argv) == 1:
            check(Path(root))
        else:
            sys.exit("usage: stencils.py [--bench]")
