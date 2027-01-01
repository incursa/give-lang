# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Rebuild the b100aeb serial-call fixtures with Give schemas and exercise fresh callers."""
from importlib.util import module_from_spec, spec_from_file_location
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

from arrays import bundle, compile_give, pin
from indexing import PREVIEW, check, run, source
from primitives import call

TRY = "private int Try(int n){return Recover(8/n,9);} "
BODIES = ["return Try(n);", "int x=Try(n);return x;"]
CLIENT = "namespace Client;import Lib; public int main(int n){return Inspect(n);}"


def answer(folder, plan, *, old=False, scalar=True):
    wire = folder / "check.json"
    wire.write_bytes(plan)
    value, failure = (None, "DivisionByZero") if old else ("9", None)
    call(wire, [("Client.main", ["0"], value, failure),
                ("Client.main", ["2"], "4", None)], scalar)


def archives(folder):
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    for body, (name, version, digest) in zip(BODIES, [
        ("Recover", 1, "7a84763be70e8069c88ac3e9edd00bbfbecbf6357b5c84f918a39b8b62626d20"),
        ("Typed", 26, "4e451473300e948d89b64cd14cc9a31bd69352debd022984998194ea307ba35a"),
    ]):
        code = "namespace Sample; " + TRY + "public serial int main(int n){" + body + "}\n"
        cases = [{"input": "0", "failure": "DivisionByZero"}, {"input": "2", "value": "4"}]
        program = source(folder, name, code, cases)
        items = {p.name: p.read_bytes() for p in folder.glob(program.name + "*")}
        schema = f"give.bundle.v{version}"
        plan = compile_give("project-plan", *tools.rebuild_options(schema, version == 1), program)
        old = folder / (name + ".old.zip")
        old.write_bytes(tools.bundle(program.name, items, plan, schema))
        check(pin(old.read_bytes()) == digest, name)
        run(sys.executable, PREVIEW, "verify", old)
        check(pin(old.read_bytes()) == digest, "archive modified")
        # A fresh build of the very same source has a new serial boundary.
        cases[0] = {"input": "0", "value": "9"}
        _, current = bundle(folder, source(folder, name, code, cases), 27)
        check(current != json.loads(plan), name)


def imports(folder):
    client = source(folder, "Client", CLIENT)
    module = folder / "Lib.module"

    def link(data):
        module.write_bytes(data)
        return compile_give("link", module, pin(data), client)

    for body, (schema, digest) in zip(BODIES, [
        (b"give.module.v4", "71661f7eb469331c507a3c7c3ba75955a546c40d3bd1fccbd6dd9c8d16af5a32"),
        (b"give.module.v20", "f592b8ec32dd9a5bdb9dd7ad488f9486f81403d6b0d604a152e144438fdc3a6e"),
    ]):
        code = "namespace Lib; " + TRY + "public serial int Inspect(int n){" + body + "}\n"
        api = source(folder, "Lib", code)
        fresh = compile_give("pack", "Lib", api)
        check(json.loads(fresh)["schema"] == "give.module.v21", schema)
        # The only change to the header for these historical sources is the
        # schema. Verify the original bytes before binding the old caller.
        prior = fresh.rstrip(b"\n").replace(b"give.module.v21", schema)
        check(pin(prior) == digest, schema)
        old = link(prior)
        check(pin(old.rstrip(b"\n")) ==
              "b9e7198635f32e9fe15bff6cdcd55e7b573ba95b0d137d40ab79fa05ae600525", schema)
        answer(folder, old, old=True)
        # The old retained model already waited on the result only.
        app = compile_give("package", "--module", module, digest, client)
        answer(folder, app, scalar=False)
        answer(folder, link(fresh))
        check(compile_give("package", "--module", module, pin(fresh), client) == app,
              "serial completion changed on the retained path")

    # A fresh client calling a historical helper still uses today's rule.
    api = source(folder, "Lib", "namespace Lib;public int Inspect(int n){return Recover(8/n,9);}")
    data = compile_give("pack", "Lib", api).rstrip(b"\n")
    check(pin(data) == "7855c652635b44a43af37984f378a07efdfed933b6ecc8485a2e45d1c4bdd697", data)
    client = source(folder, "Client", CLIENT.replace("public int", "public serial int"))
    answer(folder, link(data))


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        archives(Path(tmp))
        imports(Path(tmp))
    print("PASS serial helper recovery, old v1/v26 bundles and v4/v20 modules, current callers")
