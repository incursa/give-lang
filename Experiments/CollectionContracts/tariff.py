# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the same shipping tariff from source, pinned collections and a pinned service."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import DICT, HERE, LIB, execute, require
from readings import replay
from shipping import PIN


def quotes(entry):
    table = {"pickup": 0, "local": 475, "overnight": 1295}
    # Each insertion checks all earlier keys. Find stops on its first hit.
    build = sum(range(len(table)))
    for key in (*table, "", "LOCAL", "送"):
        search = list(table).index(key) + 1 if key in table else len(table)
        yield entry, [key], build + search, str(table.get(key, -1)), None


def check(folder):
    def stage(name, text):
        path = folder / name
        path.write_text(text, encoding="utf-8")
        path.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=name)))
        return path

    lib = folder / "Collections.module"
    lib.write_bytes(execute(LIB, "pack", "Collections", DICT))
    require(sha256(lib.read_bytes()).hexdigest() == PIN, "dictionary changed")
    deps = ["--module", lib, PIN]
    entry = ["--entry", "Shipping.main"]

    def plans(text):
        client = stage("Direct.gv", text)
        package = execute(LIB, "package", *entry, DICT, client)
        require(package == execute(LIB, "package", *deps, *entry, client), "direct and pinned tariff differ")
        return package, execute(LIB, "link", lib, PIN, client)

    code = (HERE / "Tariff.gv").read_text(encoding="utf-8")
    direct = code.replace("int Quote(", "int main(")

    def spell_out(text):
        return (text.replace("WithRate(", "WithRate<string, int>(")
                .replace("Find(", "Find<string, int>(").replace("ValueAt(", "ValueAt<string, int>("))

    require(direct.count("WithRate(") == 2 and "Find(" in direct and "ValueAt(" in direct, "expected inferred calls")
    explicit = spell_out(direct)
    package, scalar = plans(explicit)
    inline = direct.replace("    var rates = table.charges;\n", "").replace("(rates,", "(table.charges,")
    for source in [
        direct, direct.replace("var table =", "Tariff<string, int> table ="),
        direct.replace("var rates =", "Dictionary<string, int> rates ="),
        direct.replace("string", "text"),
    ]:
        require(plans(source) == (package, scalar), ("receiver changed plans", source))

    retained, linked = folder / "quote.package", folder / "quote.scalar"
    retained.write_bytes(package)
    linked.write_bytes(scalar)
    replies = replay(retained, quotes("Shipping.main"))
    replies += replay(linked, quotes("Shipping.main"), "--scalar", "Shipping.main")

    # Inlining removes a local. Compare type spellings over the same projection graph.
    require("Find(table.charges," in inline and "ValueAt(table.charges," in inline and "var rates" not in inline, inline)
    alternate = plans(inline)
    require(alternate == plans(spell_out(inline)), "inferred inline projection changed plans")
    retained.write_bytes(alternate[0])
    linked.write_bytes(alternate[1])
    replies += replay(retained, quotes("Shipping.main"))
    replies += replay(linked, quotes("Shipping.main"), "--scalar", "Shipping.main")

    service = stage("Tariff.gv", code)
    client = stage("Desk.gv", """namespace Desk;
import Shipping;
public int main(string method) { return Quote(method); }
""")
    body = execute(LIB, "pack", *deps, "Shipping", service)
    require(json.loads(body)["schema"] == "give.module.v34", "expected nested dependency schema")
    module = folder / "Shipping.module"
    module.write_bytes(body)
    partner = [module, sha256(body).hexdigest()]
    route = ["--entry", "Desk.main"]
    source = execute(LIB, "package", *route, DICT, service, client)
    sealed = execute(LIB, "package", *deps, "--module", *partner, *route, client)
    require(source == sealed, "pinned tariff changed package")
    require(scalar == execute(LIB, "link", *deps, *partner, client), "split tariff changed linked plan")
    retained.write_bytes(sealed)
    replies += replay(retained, quotes("Desk.main"))

    for old, new, error in [
        ("table.charges, method, rate", "table.charges, rate, method", "GV2082"),
        ("Find<string, int>(rates, method)", "Count(table.charges.keys)", "GV2090"),
        ("Tariff<string, int>(Add", "Tariff<int, string>(Add", "MS5108"),
    ]:
        require(explicit.count(old) == 1, old)
        bad = stage("Invalid.gv", explicit.replace(old, new))
        execute(LIB, "package", *entry, DICT, bad, reject=error)
        execute(LIB, "link", lib, PIN, bad, reject=error)
    print("PASS tariff", replies, "replies, six rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
