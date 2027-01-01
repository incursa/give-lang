# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Independent producer for checked entries. Requires only Python's standard library."""
import json
from pathlib import Path
import sys

EXAMPLES = Path(__file__).resolve().parent / "examples"


def step(slot, name, *inputs, literal=None, guard=(), effect="pure", resource=None, previous=None):
    form = {"Parameter": "argument", "Const": "constant", "Select": "select"}.get(name, "apply")
    return dict(previous=previous, activity=dict(
        id=slot, form=form, name=name, type="int", inputs=inputs, guards=guard,
        after=[], effect=effect, resource=resource, literal=literal))


def body(name, steps, roots):
    plan = dict(steps=steps, result=roots[0], roots=roots)
    return dict(schema="monad.computation.v1", exports=[dict(name=name, plan=plan)])


def quote(use_header, name="Pricing.Quote", omit_unused=False):
    args = [step(1, "Parameter", literal=0), step(2, "Parameter", literal=1)]
    # The edited source no longer uses its constant. Match the emitted
    # artifact independently, retaining the original freely authored model.
    if use_header and omit_unused:
        return body(name, args + [step(3, "Add", 1, 2)], [3])
    return body(name, args + [
        step(3, "Const", literal=5),
        step(4, "Add", 1, 2 if use_header else 3),
    ], [4])


def entry(name, fixed, callee="Pricing.Quote", source_names=False):
    host = "host.Api." if source_names else "host."
    return body(name, [
        step(1, "Const", literal=100) if fixed else step(1, "Parameter", literal=0),
        step(2, host + "Authorize", effect="ordered", resource="ledger"),
        step(3, host + "Header", effect="read"),
        step(4, "call." + callee, 1, 3, guard=[2]),
        step(5, host + "Publish", 4, guard=[2], effect="ordered", resource="ledger", previous=2),
        step(6, "Const", literal=-1, guard=[-2] if source_names else []),
        step(7, "Select", 2, 4, 6),
    ], [7, 5])


def package(exports, bodies):
    return dict(schema="give.entries.v1", exports=exports, bodies=bodies)


def demo(use_header, source_names=False):
    # The Give unit qualifies host names, keeps its helper local to Api and
    # explicitly guards the denied constant. Preserve the original seed too.
    callee = "Api.Quote" if source_names else "Pricing.Quote"
    return package(["Api.Fixed", "Api.Live"], [
        quote(use_header, callee, omit_unused=source_names), entry("Api.Fixed", True, callee, source_names),
        entry("Api.Live", False, callee, source_names)])


def shared(use_header):
    # Change the demanded argument of one helper. Half the routes are clients
    # and the rest provide a control for invalidation and edit locality.
    names = [f"Api.Route{i:03d}" for i in range(100)]
    helpers = [quote(use_header), quote(False, "Pricing.Other")]
    routes = [entry(name, i % 2 == 0, "Pricing.Quote" if i < 50 else "Pricing.Other")
              for i, name in enumerate(names)]
    return package(names, helpers + routes)


def helper_bytes():
    # An independently assembled compact fixture. Every field is a single
    # byte here, including the zigzag constant 5 and all reference counts.
    name = b"Pricing.Quote"
    return (b"GML\x00\x01" + bytes([0, 1, len(name)]) + name
            + bytes([1, 2, 0, 0, 0, 2])    # public, two i32, i32 result, two more slots
            + bytes([0, 10, 5, 2, 1, 3])   # const 5, add.checked(%1, %3)
            + bytes([4, 0]))               # result and no other completion roots


def guests_bytes():
    # A second independent producer. This time name a private helper, pass
    # lines through it and return text. All type and slot codes fit one byte.
    def name(value):
        return bytes([len(value)]) + value

    helper = name(b"Invitations.Clean")
    return (b"GML\x00\x02" + bytes([0, 0, 2])        # no records or imports, two definitions
            + helper + bytes([0, 1, 5, 5, 2])          # private, lines -> lines
            + bytes([52, 5, 1, 1, 53, 5, 1, 2, 3, 0])  # trim, nonempty, result
            + name(b"Invitations.main") + bytes([1, 1, 3, 3, 5])
            + bytes([51, 5, 1, 1, 2, 5]) + helper + bytes([1, 2])  # split, call
            + bytes([54, 5, 1, 3, 55, 5, 1, 4, 57, 3, 1, 5, 6, 0]))  # distinct, sort, join


def quota_bytes():
    # Independent linked producer. The first six types are primitives. The
    # remaining two are the scalar record and its module-qualified entry port.
    def name(value):
        data = value.encode("ascii")
        return bytes([len(data)]) + data

    pin = bytes(range(32))
    layout = "record.Counter.total.int"
    advance, read, step_name = map(name, ("Count.Advance", "Count.Read", "Next"))
    finish, make = map(name, ("Counter.Finish", "Counter.Make"))
    return (b"GML\x00\x03" + bytes([0, 2]) + name(layout) + name(layout + "@" + pin.hex())
            + bytes([2]) + advance + bytes([2]) + pin              # two parts, output pin
            + bytes([1, 0, 6, 3, 0, 0, 252, 255, 255, 255, 15])   # checked i32 constant 2147483646
            + bytes([63, 0]) + step_name + bytes([2, 1, 2])        # fold.count Next
            + bytes([76, 6, 1, 3, 4, 0, 1]) + step_name             # publish record, one step body
            + bytes([2, 0, 0, 0, 2, 0, 0, 2, 5, 0, 2, 1, 3, 4, 0])
            + read + bytes([1]) + pin                              # input pin
            + bytes([1, 6, 0, 1, 61, 0, 0, 1, 1, 2, 0, 0])        # scalar leaf, no steps
            + bytes([2]) + finish + bytes([2]) + advance + read + make + bytes([1]) + advance
            + bytes([0, 2])                                        # no host imports, two entries
            + name("Quota.Count") + bytes([1, 1, 0, 0, 1, 62, 0]) + finish + bytes([1, 1, 2, 0])
            + name("Quota.Project") + bytes([1, 1, 0, 0, 2, 62, 7]) + make
            + bytes([1, 1, 61, 0, 0, 1, 2, 3, 0]))


def save(directory):
    directory.mkdir(parents=True, exist_ok=True)

    def write(name, value):
        (directory / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")

    for edited in (False, True):
        mode = "header" if edited else "constant"
        suffix = "-edit" if edited else ""
        write(mode, demo(edited))
        write("matching-" + mode, demo(edited, True))
        write("helper" + suffix, package(["Pricing.Quote"], [quote(edited)]))
        write("shared" + suffix, shared(edited))
    # This deliberately strips the envelope for the *legacy* control only.
    write("legacy-plan", quote(False))
    (directory / "authored.gmb").write_bytes(helper_bytes())
    (directory / "invitations.gmb").write_bytes(guests_bytes())

    def variant(name, before, after):
        text = (EXAMPLES / (name + ".gv")).read_text(encoding="utf-8")
        if text.count(before) != 1:
            raise ValueError(f"Expected a single {before!r} in {name}")
        (directory / (name + "-edit.gv")).write_text(text.replace(before, after), encoding="utf-8")

    variant("Quote", "amount + fee", "amount + header")
    variant("Periods", "3652059", "3652058")


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--quote" and sys.argv[2] in ("constant", "header"):
        # No Give examples are needed to construct a checked model directly.
        print(json.dumps(demo(sys.argv[2] == "header"), indent=2))
    elif sys.argv[1:] == ["--quota"]:
        sys.stdout.buffer.write(quota_bytes())
    elif sys.argv[1:] == ["--guests"]:
        sys.stdout.buffer.write(guests_bytes())
    elif len(sys.argv) == 2 and not sys.argv[1].startswith("--"):
        save(Path(sys.argv[1]))
    else:
        sys.exit("Usage: author.py OUTPUT-DIR | --quote constant|header | --guests | --quota")
