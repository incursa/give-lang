# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Round-trip signed loop starts after building ModelLanguage/Tool and RequestHost."""
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from columns import require
from lines import HOST, convert

HERE = Path(__file__).resolve().parent
HEADER = b"give.model.0 checked.starts.1\n"
STEP = b"\x0eWindow.Advance"
LINKED = HEADER + b"""type t0 = "iteration.int"

part Window.Sum
  main(%1: i32) -> i32
    %2: i32 = const 0
    %3: i32 = const 5
    %4: i32 = iterate.range Step pure(%1, %2, %3)
    result %4
  end
  step Step(%1: i32, %2: i32, %3: i32) -> t0
    %4: i32 = const 0
    %5: bool = truth(%4)
    %6: i32 = add.checked(%1, %2)
    %7: t0 = iteration.result(%5, %6)
    result %7
  end
end
route Window.Run(Window.Sum)

export Window.Read(%1: i32) -> i32
  %2: i32 = use Window.Run(%1)
  result %2
end
"""


def binary():
    # Profile 19. No record, one descriptor, no parts, routes or imports.
    header = b"GML\0\x13\x00\x01\x0diteration.int" + bytes(3) + b"\x02"
    step = STEP + bytes([0, 3, 0, 0, 0, 14, 5,
                         0, 0, 0, 11, 0, 2, 2, 4, 15, 2, 1, 5,
                         5, 0, 2, 1, 2, 82, 14, 2, 6, 7, 8, 0])
    root = (b"\x0aWindow.Sum" + bytes([1, 3, 0, 0, 0, 0, 1, 105, 0]) + STEP +
            bytes([0, 3, 1, 2, 3, 4, 0]))
    return header + step + root


def roundtrip(folder, source):
    raw = convert(folder, "gasm", source, "gmb", "starts")
    data = convert(folder, "gmb", raw, "json", "starts")
    require(json.loads(data)["schema"] == "give.entries.v20", "Missing counted range")
    require(convert(folder, "json", data, "gmb", "starts") == raw, "Changed compact program")
    require(convert(folder, "json", data, "gasm", "starts") == source, "Changed text")
    for ext, content, target in (("json", data, "gasm"), ("gasm", source, "gmb"), ("gmb", raw, "json")):
        convert(folder, ext, content, target, "folds", reject=True)
    for forged in (raw[:4] + b"\x12" + raw[5:], raw[:-1], raw + b"\0"):
        convert(folder, "gmb", forged, "gasm", "starts", reject=True)
    convert(folder, "json", data.replace(b"give.entries.v20", b"give.entries.v18"), "gmb", "starts", reject=True)
    return raw, data


def serve(folder, data, name, cases):
    model = folder / "requests.json"
    model.write_bytes(data)
    lines = [json.dumps(dict(id=str(i), entry=name, args=list(map(str, args)))) for i, (args, _) in enumerate(cases)]
    frames = ("\n".join(lines) + "\n").encode()
    for mode in ([], ["--checked"]):
        output = subprocess.check_output(["dotnet", HOST, "--serve", model, "--iteration-limit", "6", *mode],
                                         input=frames, timeout=30)
        rows = [json.loads(line) for line in output.splitlines()]
        require(len(rows) == len(cases), rows)
        for index, (row, (_, expected)) in enumerate(zip(rows, cases)):
            ok = isinstance(expected, int)
            require(row["id"] == str(index) and row["value"] == (str(expected) if ok else None)
                    and row["failure"] == (None if ok else expected)
                    and row["calls"] == [] and row["publication"] is None, row)


def test(folder):
    text = (HERE / "examples/WindowStart.gasm").read_bytes()
    raw, data = roundtrip(folder, text)
    require(raw == binary(), "Changed compact opcode or operand order")
    for wrong in [b"(%1, %2)", b"(%1, %2, %3, %1)"]:
        convert(folder, "gasm", text.replace(b"pure(%1, %2, %3)", b"pure" + wrong), "json", "starts", reject=True)
    convert(folder, "gasm", text.replace(b"iterate.range", b"iterate.count"), "json", "starts", reject=True)
    convert(folder, "gmb", raw.replace(bytes([105, 0]) + STEP, bytes([106, 0]) + STEP), "json", "starts", reject=True)
    lo, hi = -(2**31), 2**31 - 1
    cases = [((lo, 0, hi), lo), ((hi, 7, lo), 7), ((hi-1, 0, hi), hi-1),
             ((hi-1, 2, hi), "Overflow"), ((2, 9, 5), 18), ((0, 9, 6), 24),
             ((0, 9, 7), "IterationLimit"), ((4, 8, 4), 8)]
    serve(folder, data, "Window.Sum", cases)
    _, linked = roundtrip(folder, LINKED)
    library = json.loads(linked)["library"]
    require(library["schema"] == "give.composition.v14" and
            library["parts"][0]["plan"]["schema"] == "give.scalar.v20", library)
    serve(folder, linked, "Window.Read", [((-1,), 9), ((-2,), "IterationLimit"), ((3,), 7), ((5,), 0)])
    print("PASS explicit starts in hand-written entries and linked scalar programs, boundaries and quotas")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        test(Path(temp))
