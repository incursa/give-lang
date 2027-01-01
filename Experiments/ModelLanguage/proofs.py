# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare Give and independent JS-authored theorems. Run python3 -B Experiments/ModelLanguage/proofs.py [NEW_DIRECTORY]."""
import argparse
from base64 import b64decode
from hashlib import sha256
import json
from pathlib import Path
from struct import pack
import subprocess
from tempfile import TemporaryDirectory

from specialize import HOST, LIB, MODEL, ROOT, require, run

ENTRY = "Incursa.FastDigits.Digit"
ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
ALIASES = {"O": "0", "I": "1", "L": "1"}
LIBRARIES = [("FrozenCollections", "examples/collections/FrozenDictionary.gv"),
             ("Incursa.Encoding", "examples/fastid/dictionary/Encoding.gv")]
CLIENT = ROOT / "examples/fastid/frozen/Alphabet.gv"
COLLECTIONS = ROOT / "examples/collections"
BASELINE = "ff33dbc0987507117eee4c9f143d0e3b348e0e0e645352be61da927164c51405"

KEEP = """namespace Check.Arithmetic;
public theorem KeepLeft(int x) proves x + 0 == x {
    by AddZero(x);
    rewrite forward;
}
"""
PREDICATES = COLLECTIONS / "predicates/Predicates.gv"
LEMMA = """namespace Check.Rows;
import Give.Predicates;
public theorem ReadLemma(int[] c, int i) proves c[i] == i {
    requires ForAll<int>(c, (int j) => c[j] == j);
    requires InBounds<int>(c, i);
    by Instantiate(0, i, 1);
}
"""
USE = """namespace Check.Reuse;
import Check.Rows;
import Give.Predicates;
public theorem ViaLemma(int[] data, int key) proves data[key] == key {
    requires ForAll<int>(data, (int j) => data[j] == j);
    requires InBounds<int>(data, key);
    by Use(ReadLemma, data, key, 0, 1);
    rewrite forward;
}
"""


def write(path, text):
    path.write_text(text, encoding="utf-8")
    return path


def produce(folder):
    # Run a single copied script in isolation before asking Give for any
    # theorem bytes. The foreign producer gets only an example selector.
    standalone = folder / "standalone"
    standalone.mkdir()
    script = standalone / "theorems.cjs"
    script.write_bytes((ROOT / "Experiments/PipelineJS/theorems.cjs").read_bytes())
    lemma = write(folder / "Lemma.gv", LEMMA)
    use = write(folder / "Use.gv", USE)
    declarations = {
        "ordinal": (COLLECTIONS / "Ordinals.gv",),
        "progressions": (COLLECTIONS / "Progressions.gv", PREDICATES),
        "keep": (write(folder / "Keep.gv", KEEP),),
        "lemma": (lemma, PREDICATES),
        "use": (use, lemma, PREDICATES),
    }
    result = {}
    for name, sources in declarations.items():
        data = subprocess.check_output(["node", script, name], cwd=standalone, stdin=subprocess.DEVNULL)
        foreign = folder / (name + ".json")
        foreign.write_bytes(data)
        result[name] = (sources, (foreign,))
    for name, (sources, (foreign,)) in result.items():
        wire = foreign.read_bytes()
        compiled = run(LIB, "proofs", *sources)
        require(compiled == wire, (name, "wire mismatch", sha256(compiled).hexdigest(), sha256(wire).hexdigest()))
        require(json.loads(wire)["schema"] == "give.theorems.v1", name)
        require(run(LIB, "proofs", foreign) == wire, ("foreign read/write", name))
        print(json.dumps(dict(example=name, sourceSha256={p.name: sha256(p.read_bytes()).hexdigest() for p in sources},
                              theoremBytes=len(wire), theoremSha256=sha256(wire).hexdigest())))
    require(run(LIB, "proofs", PREDICATES, lemma, use) == (folder / "use.json").read_bytes(), "import order")
    run(LIB, "proofs", use, PREDICATES, reject=b"GV2113")
    private = write(folder / "Private.gv", LEMMA.replace("public theorem", "private theorem"))
    run(LIB, "proofs", use, private, PREDICATES, reject=b"GV2113")
    wrong = write(folder / "Wrong.gv", USE.replace("key, 0, 1", "key, 0, 0"))
    run(LIB, "proofs", wrong, lemma, PREDICATES, reject=b"GV2112")
    invalid = json.loads((folder / "ordinal.json").read_bytes())
    invalid["theorems"][0]["steps"][0]["references"] = [0, 0]
    bad = write(folder / "Invalid.json", json.dumps(invalid, separators=(",", ":")))
    run(LIB, "proofs", bad, reject=b"Instantiate")
    return result


def column(values):
    def digest(*parts):
        return sha256("\0".join(("give.frozen.type.v1", *parts)).encode()).hexdigest()
    item = digest("owned-tree-le.v1", "scalar", "int")
    identity = digest("collection-le.v1", "Array", item, "")
    return b"GIVECOL1" + bytes.fromhex(identity) + pack(f"<i{len(values)}i", len(values), *values)


ORDINALS = range(32)
OFFSETS = column([ALPHABET.find(chr(code)) + 1 for code in range(ord("0"), ord("Z") + 1)])


def compile_all(inputs, client, proofs, entry=ENTRY):
    # Every approved source/module × Give/foreign combination must deliver
    # exactly the same runtime package. Only one copy then needs reloading.
    wires = []
    for libraries in inputs:
        for files in proofs:
            flags = [arg for file in files for arg in ("--proofs", file)]
            raw = run(LIB, "package", "--specialize", *flags, "--entry", entry,
                      "--const-iterations", "635", *libraries, client)
            require(not wires or raw == wires[0], ("package mismatch", client, libraries, files))
            wires.append(raw)
    return wires[0]


def digit_cases(values, fault=False):
    # Direct char input does not uppercase. These are sample replays.
    for code in [*range(128), 128, 233, 0xD7FF, 0xE000, 0xFEFF, 0xFFFD, 0x10000, 0x10FFFF]:
        char = chr(code)
        row = ALPHABET.find(ALIASES.get(char, char))
        if fault and row < 0:
            yield [char], None, "DivisionByZero"
        else:
            yield [char], str(values[row] if row >= 0 else -1), None
    for invalid in ([], [None], [1], [""], ["ab"]):
        yield invalid, None, "InvalidRequest"
    yield ["O"], str(values[0]), None


def execute(host, path, entry, rows):
    data = b"".join((json.dumps(dict(id=str(i), entry=entry, args=args)) + "\n").encode()
                    for i, (args, _, _) in enumerate(rows))
    for mode in (["--checked"], []):
        output = run(host, "--serve", path, "--workers", "1", "--iteration-limit", "0", *mode, data=data)
        replies = [json.loads(line) for line in output.splitlines()]
        require(len(replies) == len(rows), (path, mode, len(replies)))
        for i, ((args, value, failure), reply) in enumerate(zip(rows, replies)):
            require(reply == dict(id=str(i), value=value, failure=failure, calls=[], publication=None),
                    (path, mode, args, reply, value, failure))


def replay(folder, raw, readers, rows, expected, entry=ENTRY):
    folder.mkdir()
    original, listing, compact, decoded = (folder / name for name in
                                           ("package.json", "view.gasm", "model.gmb", "read.json"))
    original.write_bytes(raw)
    model = readers / MODEL
    profile, label, version = ("columns", "columns", 15) if expected else ("numeric", "entries", 1)
    for src, dst in ((original, listing), (listing, compact), (compact, decoded)):
        run(model, profile, src, dst)
    gasm, gmb = listing.read_bytes(), compact.read_bytes()
    require(gasm.startswith(f"give.model.0 checked.{label}.1\n".encode()) and
            gmb.startswith(b"GML\0" + bytes([version])), folder)
    require(decoded.read_bytes() == raw, (folder, "changed package"))
    for path in (listing, compact):
        second = folder / ("again" + path.suffix)
        run(model, profile, decoded, second)
        require(second.read_bytes() == path.read_bytes(), (folder, "noncanonical GML", path))
    if expected:
        prior = folder / "lines.gasm"
        run(model, "lines", decoded, prior, reject=b"columns profile")
        require(not prior.exists(), "unexpected older profile output")

    doc = json.loads(raw)
    require(doc["schema"] == f"give.entries.v{version}" and doc["exports"] == [entry], folder)
    activities = [s["activity"] for b in doc["bodies"] for e in b["exports"] for s in e["plan"]["steps"]]
    windows = [b64decode(a["bytes"], validate=True) for a in activities if "bytes" in a]
    require(windows == expected, (folder, "unexpected columns", list(map(len, windows))))
    require(sum(a["name"] == "ColumnGet.int" for a in activities) == len(windows), "unexpected read count")
    for path in (original, decoded):
        execute(readers / HOST, path, entry, rows)
    print(json.dumps(dict(model=folder.name, sha256=sha256(raw).hexdigest(), bodies=len(doc["bodies"]),
                          activities=len(activities), storedColumnBytes=sum(map(len, windows)),
                          jsonBytes=len(raw), gasmBytes=len(gasm), gmbBytes=len(gmb))))
    return {a["name"] for a in activities}


def test(folder, readers):
    models = produce(folder)
    sources = [src for _, src in LIBRARIES]
    pinned = []
    for namespace, src in LIBRARIES:
        data = run(LIB, "pack", namespace, src)
        file = folder / (namespace + ".json")
        file.write_bytes(data)
        pinned.extend(["--module", file, sha256(data).hexdigest()])
    inputs = [sources, pinned]
    before = compile_all(inputs, CLIENT, [()])
    require(sha256(before).hexdigest() == BASELINE, "ordinary specialized control changed")
    ordinary = list(digit_cases(ORDINALS))
    baseline_ops = replay(folder / "ordinary", before, readers, ordinary, [column(ORDINALS), OFFSETS])
    after = compile_all(inputs, CLIENT, models["ordinal"])
    proved_ops = replay(folder / "proved", after, readers, ordinary, [OFFSETS])
    require(proved_ops - baseline_ops == {"Copy"}, ("unexpected operations", proved_ops - baseline_ops))

    require(compile_all(inputs, CLIENT, models["lemma"]) == before, "a lemma alone enabled rewriting")
    require(compile_all(inputs, CLIENT, models["use"]) == after, "prior lemma application changed the rewrite")
    require(compile_all(inputs, CLIENT, models["progressions"]) == before, "inapplicable rule changed Digit")

    client = CLIENT.read_text(encoding="utf-8")
    old = "digit || letter, key), position);"
    require(client.count(old) == 1, "missing constructor control")
    for name, expression, values in [
        ("double", "position + position", [2*i for i in ORDINALS]),
        ("shifted", "position + 7", [i+7 for i in ORDINALS]),
        ("changed", "if (position == 31) { 42 } else { position }", [*range(31), 42]),
    ]:
        src = write(folder / (name + ".gv"), client.replace(old, f"digit || letter, key), {expression});"))
        control = compile_all(inputs, src, [()])
        require(compile_all(inputs, src, models["ordinal"]) == control, "nonidentity values rewritten")
        cases = list(digit_cases(values))
        replay(folder / (name + "-before"), control, readers, cases, [column(values), OFFSETS])
        if name != "changed":
            optimized = compile_all(inputs, src, models["progressions"])
            replay(folder / (name + "-after"), optimized, readers, cases, [OFFSETS])

    # A fallback fault is observable only on misses, including in-range holes.
    require(client.count("Positions, key, -1") == 1, "missing fallback control")
    fault = write(folder / "Fault.gv", client.replace("Positions, key, -1", "Positions, key, 1 / 0"))
    cases = list(digit_cases(ORDINALS, fault=True))
    replay(folder / "fault-before", compile_all(inputs, fault, [()]), readers, cases, [column(ORDINALS), OFFSETS])
    replay(folder / "fault-after", compile_all(inputs, fault, models["ordinal"]), readers, cases, [OFFSETS])

    keep = write(folder / "Cost.gv", "namespace Cost;\npublic int Base(int x) { return x + 0; }\n")
    cases = [([str(i)], str(i), None) for i in (-2147483648, -1, 0, 1, 2147483647)]
    for name, proofs in [("keep-before", [()]), ("keep-after", models["keep"])]:
        raw = compile_all([[]], keep, proofs, "Cost.Base")
        ops = replay(folder / name, raw, readers, cases, [], "Cost.Base")
        require(("Add" in ops) == (name == "keep-before"), "AddZero")

    run(LIB, "package", "--specialize", "--proofs", folder / "Invalid.json", "--entry", ENTRY,
        *sources, CLIENT, reject=b"Instantiate")
    print("PASS Give and JS theorem bytes, source and pinned execution, GML, checked and guided replay")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", nargs="?", type=Path)
    parser.add_argument("--readers", type=Path, help="checkout containing prebuilt Release ModelTool and RequestHost")
    args = parser.parse_args()
    readers = args.readers.resolve() if args.readers else ROOT
    for project in (["Library"] if args.readers else ["Library", "ModelLanguage/Tool", "RequestHost"]):
        run("build", "Experiments/" + project, "-c", "Release", "-m:2", "-nr:false", "-v:q", "-p:NuGetAudit=false")
    if args.output:
        dest = args.output.resolve()
        dest.mkdir()
        test(dest, readers)
    else:
        (ROOT / "tmp").mkdir(exist_ok=True)
        with TemporaryDirectory(prefix="proofs.", dir=ROOT / "tmp") as tmp:
            test(Path(tmp), readers)
