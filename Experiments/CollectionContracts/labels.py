# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""A focused consumer of bool results and int[] generic helper ports."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import HERE, LIB, execute, require
from readings import replay


def signs(scalar):
    for changed, label in ((7, ""), (-1, "🎸")):
        rows = [(7, "oats"), (0, ""), (changed, label)]
        signs_by_bin = {k: f"{k}=[{v}]" for k, v in rows}
        for bin_id, newest, truncated in [
            (0, False, False), (7, False, False), (9, False, False), (9, True, False), (0, True, True)
        ]:
            fields = dict(bin=str(bin_id), changed=str(changed), label=label, newest=newest, truncated=truncated)
            target = rows[-1][0] if newest else bin_id
            value = "invalid" if truncated else signs_by_bin.get(target, "missing")
            args = [dict(type="Query", fields=fields)] if scalar else list(fields.values())
            yield "Signs.main" if scalar else "Signs.Display", args, 0 if truncated else len(rows), value, None
    if not scalar:
        for key, empty, value in ((7, True, "missing"), (7, False, "0"), (0, False, "missing")):
            yield "Signs.Stock", [str(key), empty], 0 if empty else 1, value, None


def check(folder):
    def stage(name):
        file = folder / name
        file.write_bytes((HERE / name).read_bytes())
        (folder / (name + ".json")).write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return file

    source = stage("LabelBatch.gv")
    client = stage("BinSigns.gv")
    module = folder / "Labels.module"
    packed = execute(LIB, "pack", "Labels", source)
    module.write_bytes(packed)
    digest = sha256(packed).hexdigest()
    exports = ["--entry", "Signs.Display", "--entry", "Signs.Stock"]
    direct = execute(LIB, "package", *exports, source, client)
    pinned = execute(LIB, "package", "--module", module, digest, *exports, client)
    require(direct == pinned, "source and pinned packages differ")
    package = folder / "Signs.package"
    package.write_bytes(pinned)
    scalar = folder / "Signs.scalar"
    scalar.write_bytes(execute(LIB, "link", module, digest, client))
    replies = replay(package, signs(False)) + replay(scalar, signs(True), "--scalar", "Signs.main")
    # Never confuse a payload array with the fixed key type or an integer with a truth value.
    original = source.read_bytes()
    for bad in ("public int[] Wrong<T>(Batch<T> b) { return b.values; }",
                "public Lookup<T> Wrong<T>(T x) { return Lookup<T>(1, x); }"):
        source.write_bytes(original + (bad + "\n").encode())
        execute(LIB, "pack", "Labels", source, reject="GV2082")
    print("PASS Labels", replies, "replies and 2 open type errors", json.loads(packed)["schema"], digest)


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
