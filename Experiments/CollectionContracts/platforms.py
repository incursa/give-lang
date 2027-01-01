# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise a generic station directory with a fixed, ordinal string key."""
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from check import DICT, HERE, LIB, execute, require
from readings import replay
from shipping import PIN


def requests():
    platforms = {"\u00c5": 0, "A\u030a": 12, "B": 2}
    names = {"\u00c5": "", "A\u030a": "北口"}
    for code in (*platforms, "", "å", "A", "b"):
        # Each insertion visits all previous keys. Only a hit demands the signs.
        visits = sum(range(len(platforms)))
        if code in platforms:
            visits += list(platforms).index(code) + 1 + sum(range(len(names)))
            visits += list(names).index(code) + 1 if code in names else len(names)
            value = f"Platform {platforms[code]} [{names.get(code, 'unsigned')}]"
        else:
            visits += len(platforms)
            value = "unknown"
        yield "Desk.main", [code], visits, value, None


def pair(text):
    # The earlier compiler needs a second parameter to carry the key type.
    source = (text.replace("Directory<V>", "Directory<K, V>")
              .replace("Dictionary<string, V>", "Dictionary<K, V>")
              .replace("Register<V>", "Register<K, V>")
              .replace("string code, V item", "K code, V item")
              .replace("Add<string, V>", "Add<K, V>"))
    return re.sub(r"Directory<(int|string)>", r"Directory<string, \1>", source)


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
    desk = stage("Desk.gv", """namespace Desk;
import Transit;
public string main(string code) { return Platform(code); }
""")
    entry = ["--entry", "Desk.main"]

    def plans(text):
        service = stage("Platforms.gv", text)
        direct = execute(LIB, "package", *entry, DICT, service, desk)
        data = execute(LIB, "pack", *deps, "Transit", service)
        require(json.loads(data)["schema"] == "give.module.v34", "expected nested directory")
        module = folder / "Transit.module"
        module.write_bytes(data)
        pin = [module, sha256(data).hexdigest()]
        sealed = execute(LIB, "package", "--module", *pin, *deps, *entry, desk)
        require(direct == sealed, "source and sealed directories differ")
        return sealed, execute(LIB, "link", *deps, *pin, desk)

    def verify(models):
        package, scalar = folder / "desk.package", folder / "desk.scalar"
        package.write_bytes(models[0])
        scalar.write_bytes(models[1])
        return replay(package, requests()) + replay(scalar, requests(), "--scalar", "Desk.main")

    original = (HERE / "Platforms.gv").read_text(encoding="utf-8")
    previous = plans(pair(original))
    # The old two-parameter application must retain its original executable bytes.
    require(sha256(previous[0]).hexdigest() == "a24afe5e5651bc3ed4d26d8416df51bdffc7ccdf1ecd49ce88a771e7e46890b2",
            "two-parameter package changed")
    require(sha256(previous[1]).hexdigest() == "a40f5c7445c8fb450aa6e68e75a799b4f2c62866b29212950db15fbcdd856880",
            "two-parameter link changed")
    current = plans(original)
    # Retained bodies name the specialized helpers. Linked scalars erase those names.
    require(previous[1] == current[1], "fixing the key changed the scalar")
    require(current == plans(original.replace("string", "text")), "text alias changed plans")
    explicit = (original.replace("Register(", "Register<int>(")
                .replace("Register<int>(names,", "Register<string>(names,")
                .replace("Register<int>(named,", "Register<string>(named,")
                .replace("Find(", "Find<string, int>(").replace("ValueAt(", "ValueAt<string, int>(")
                .replace("GetOr(", "GetOr<string, string>("))
    require(current == plans(explicit), "inference changed plans")
    replies = verify(previous) + verify(current)

    for old, new, error in [
        ("catalog.byCode, code, item", "catalog.byCode, item, code", "GV2082"),
        ("Find(platforms.byCode, code)", "Count(platforms.byCode.keys)", "GV2090"),
        ("Empty<string, int>()", "Dictionary<string, int>(string[](), int[]())", "GV2090"),
        ("Empty<string, int>()", "Empty<int, int>()", "MS5108"),
        ("Empty<string, int>()", "Empty<string, string>()", "MS5108"),
    ]:
        require(original.count(old) == 1, old)
        bad = stage("Invalid.gv", original.replace(old, new))
        execute(LIB, "package", *entry, DICT, bad, desk, reject=error)
        execute(LIB, "pack", *deps, "Transit", bad, reject=error)
    print("PASS station directory", replies, "replies, ten rejections")


if __name__ == "__main__":
    with TemporaryDirectory() as folder:
        check(Path(folder))
