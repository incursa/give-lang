# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Source-independent trial for one checked int -> int console entry with text constants."""
import json
import re
from pathlib import Path

PROFILE = "literal.lab.0"
ARTIFACT = 16 << 20
PAYLOAD = 1 << 20
UNITS = 1 << 20
MAX_SLOTS = 256
MIN, MAX = -(1 << 31), (1 << 31) - 1

# A fixed set for this comparison. The ordinary checked profiles are unchanged.
# Each signature gives the inputs followed by the result. T unifies within a slot.
SIGNATURES = {
    "Parameter": "int", "Const": "int", "Text": "text",
    "Less": "int int int", "Same": "T T bool", "Flag": "bool int",
    "Mul": "int int int", "FormatInt": "int text", "Concat": "text text text",
    "Select": "int T T T", "WriteLine": "text int", "Copy": "T T",
    "Length": "text int", "CodePointCount": "text int", "CodePointAt": "text int int",
    "Add": "int int int", "Sub": "int int int", "Div": "int int int",
    "Require": "int T T", "Greater": "int int bool", "Truth": "int bool"
}
TYPES = ("int", "bool", "text")
OPS = tuple(SIGNATURES)
HEADERS = {"inline": b"GLT\x00I", "pool": b"GLT\x00P"}


def require(ok, detail):
    if not ok:
        raise ValueError(detail)


def number(x, low=MIN, high=MAX):
    return type(x) is int and low <= x <= high


def utf8(value):
    require(type(value) is str, "Expected a text value")
    try:
        return value.encode("utf-8", "strict")
    except UnicodeEncodeError as exc:
        raise ValueError("Unpaired surrogate in string") from exc


def validate(program):
    require(isinstance(program, dict) and set(program) == {"profile", "entry", "steps", "result", "complete"}
            and program["profile"] == PROFILE, "Expected the isolated literal.lab.0 program")
    name = program["entry"]
    require(type(name) is str and len(name) <= 200 and
            re.fullmatch(r"[A-Za-z_][A-Za-z_0-9]*(?:\.[A-Za-z_][A-Za-z_0-9]*)*\.main", name),
            "Expected a qualified main")
    steps = program["steps"]
    require(type(steps) is list and 1 <= len(steps) <= MAX_SLOTS, "Expected 1..256 slots")
    previous, charged = None, 0
    for slot, s in enumerate(steps, 1):
        where = f"Slot %{slot}"
        require(type(s) is dict and number(s.get("id"), slot, slot) and
                type(s.get("op")) is str and s["op"] in SIGNATURES and s.get("type") in TYPES,
                f"{where} has an unknown operation, type or occurrence")
        op = s["op"]
        inputs, guards, after = (s.get(key, []) for key in ("inputs", "guards", "after"))
        fields = {"id", "type", "op"}
        for key, xs in (("inputs", inputs), ("guards", guards), ("after", after)):
            require(type(xs) is list and len(xs) <= MAX_SLOTS and all(
                number(i, 1 - slot if key == "guards" else 1, slot - 1) and i != 0 for i in xs),
                f"{where} has invalid {key}")
            if xs:
                fields.add(key)
        require(len(set(after)) == len(after), f"{where} repeats a prerequisite")
        require((op == "Parameter") == (slot == 1), "Expected one leading i32 argument")
        if op in ("Parameter", "Const", "Text"):
            fields.add("value")
            if op == "Text":
                size = len(utf8(s.get("value")))
                require(size <= PAYLOAD, f"{where} literal exceeds {PAYLOAD} UTF-8 bytes")
                charged += size
                require(charged <= PAYLOAD, f"{where} takes literal occurrences to {charged} UTF-8 bytes (limit {PAYLOAD})")
            else:
                require(number(s.get("value")) and (op != "Parameter" or s["value"] == 0),
                        f"{where} has an invalid i32 immediate")
        if op == "WriteLine":
            if previous is not None:
                fields.add("previous")
                require(number(s.get("previous"), previous, previous), f"{where} has a stale stdout predecessor")
            previous = slot
        require(fields == set(s), f"{where} has missing or extraneous fields")
        types = [steps[i - 1]["type"] for i in inputs] + [s["type"]]
        signature = SIGNATURES[op].split()
        variable = types[0] if op == "Same" else types[-1]
        require(types == [variable if t == "T" else t for t in signature] and
                (op != "Same" or variable != "text"), f"{where} has the wrong signature for {op}")
        for j, guard in enumerate(guards):
            producer = steps[abs(guard) - 1]
            prior = producer.get("guards", [])
            require(producer["type"] == "int" and len(prior) <= j and guards[:len(prior)] == prior,
                    f"{where} has an inaccessible predicate")
        for j, ref in enumerate(inputs):
            prior = steps[ref - 1].get("guards", [])
            require(guards[:len(prior)] == prior or
                    (op == "Select" and j > 0 and prior == guards + [inputs[0] if j == 1 else -inputs[0]]),
                    f"{where} uses an out-of-scope operand")
    result, complete = program["result"], program["complete"]
    require(number(result, 1, len(steps)) and steps[result - 1]["type"] == "int" and
            "guards" not in steps[result - 1], "Expected an unguarded i32 result")
    require(type(complete) is list and all(number(n) for n in complete) and
            complete == ([] if previous in (None, result) else [previous]), "Stale completion list")
    return program


def listing(program):
    """One instruction per line, separate from the optional source map."""
    validate(program)

    def dump(item):
        # Preserve readable Unicode. Escape characters that some viewers
        # treat as line breaks so a single slot stays on one line.
        text = json.dumps(item, ensure_ascii=False, separators=(", ", ": "))
        return text.replace("\u0085", "\\u0085").replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")

    keys = ("id", "type", "op", "value", "inputs", "guards", "after", "previous")
    items = ",\n".join("    " + dump({k: step[k] for k in keys if k in step}) for step in program["steps"])
    text = ('{\n  "profile": ' + dump(PROFILE) + ',\n  "entry": ' + dump(program["entry"]) +
            ',\n  "steps": [\n' + items + '\n  ],\n  "result": ' + str(program["result"]) +
            ',\n  "complete": ' + dump(program["complete"]) + '\n}\n')
    data = utf8(text)
    require(len(data) <= ARTIFACT, "Listing exceeds 16 MiB")
    return data


def parse(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, "Repeated member")
            result[key] = value
        return result
    require(len(data) <= ARTIFACT, "Listing exceeds 16 MiB")
    try:
        return validate(json.loads(data.decode("utf-8", "strict"), object_pairs_hook=unique))
    except RecursionError as exc:
        raise ValueError("Excessive nesting") from exc


def compact(program, mode):
    validate(program)
    require(mode in HEADERS, "Expected inline or pool")
    data = bytearray(HEADERS[mode])

    def u(n):
        while n > 127:
            data.append(128 | (n & 127))
            n >>= 7
        data.append(n)

    def signed(n):
        u((n << 1) ^ (n >> 31))

    def string(value):
        raw = utf8(value)
        u(len(raw))
        data.extend(raw)

    string(program["entry"])
    steps = program["steps"]
    if mode == "pool":
        values = dict.fromkeys(s["value"] for s in steps if s["op"] == "Text")
        u(len(values))
        for index, text in enumerate(values):
            values[text] = index
            string(text)
    u(len(steps))
    for s in steps:
        op = s["op"]
        flags = (1 if "guards" in s else 0) | (2 if "after" in s else 0) | (4 if "previous" in s else 0)
        data.append(OPS.index(op) | (TYPES.index(s["type"]) << 5) | (128 if flags else 0))
        if op == "Const":
            signed(s["value"])
        elif op == "Text":
            if mode == "pool":
                u(values[s["value"]])
            else:
                string(s["value"])
        for ref in s.get("inputs", []):
            u(ref)
        if flags:
            data.append(flags)
        for key in ("guards", "after"):
            if key in s:
                u(len(s[key]))
                for ref in s[key]:
                    signed(ref) if key == "guards" else u(ref)
        if "previous" in s:
            u(s["previous"])
    u(program["result"])
    u(len(program["complete"]))
    for root in program["complete"]:
        u(root)
    require(len(data) <= ARTIFACT, "Compact input exceeds 16 MiB")
    return bytes(data)


def decode(data, mode):
    require(mode in HEADERS and len(data) <= ARTIFACT and data.startswith(HEADERS[mode]),
            "Bad literal version, representation or size")
    pos = len(HEADERS[mode])

    def byte():
        nonlocal pos
        require(pos < len(data), "Truncated byte")
        pos += 1
        return data[pos - 1]

    def u(limit):
        result = 0
        for shift in range(0, 35, 7):
            b = byte()
            require(shift == 0 or b != 0, "Nonminimal integer")
            result |= (b & 127) << shift
            require(result <= limit, "Excessive count, length or reference")
            if b < 128:
                return result
        raise ValueError("Integer exceeds 32 bits")

    def signed():
        z = u(0xffffffff)
        return (z >> 1) ^ -(z & 1)

    def string(limit):
        nonlocal pos
        length = u(limit)
        end = pos + length
        require(end <= len(data), "Truncated string")
        text = data[pos:end].decode("utf-8", "strict")
        pos = end
        return text, length

    name, _ = string(200)
    pool, budget = [], PAYLOAD
    if mode == "pool":
        for _ in range(u(MAX_SLOTS)):
            value, length = string(budget)
            budget -= length
            pool.append((value, length))
    steps, budget = [], PAYLOAD
    for slot in range(1, u(MAX_SLOTS) + 1):
        tag = byte()
        code, t = tag & 31, (tag >> 5) & 3
        require(code < len(OPS) and t < len(TYPES), "Unknown operation or type")
        op = OPS[code]
        node = dict(id=slot, type=TYPES[t], op=op)
        if op == "Parameter":
            node["value"] = 0
        elif op == "Const":
            node["value"] = signed()
        elif op == "Text":
            if mode == "pool":
                index = u(len(pool) - 1)
                value, length = pool[index]
            else:
                value, length = string(budget)
            require(length <= budget, f"Literal budget exceeded at %{slot}")
            node["value"] = value
            budget -= length
        arity = len(SIGNATURES[op].split()) - 1
        if arity:
            node["inputs"] = [u(slot - 1) for _ in range(arity)]
        if tag & 128:
            flags = byte()
            require(1 <= flags <= 7, "Invalid obligation mask")
            if flags & 1:
                node["guards"] = [signed() for _ in range(u(MAX_SLOTS))]
            if flags & 2:
                node["after"] = [u(slot - 1) for _ in range(u(MAX_SLOTS))]
            if flags & 4:
                node["previous"] = u(slot - 1)
        steps.append(node)
    program = dict(profile=PROFILE, entry=name, steps=steps, result=u(len(steps)),
                   complete=[u(len(steps)) for _ in range(u(1))])
    require(pos == len(data), "Trailing compact data")
    # This verifies field order, first-use interning, absence of duplicate or
    # unused pool entries, signatures, every edge and both completion claims.
    require(compact(program, mode) == data, "Noncanonical compact program")
    return program


def read(path):
    path = Path(path)
    with path.open("rb") as stream:
        data = stream.read(ARTIFACT + 1)
    require(len(data) <= ARTIFACT, "Artifact exceeds 16 MiB")
    if path.suffix == ".glt":
        return parse(data)
    require(path.suffix in (".gli", ".glp"), "Expected .glt, .gli or .glp")
    return decode(data, "inline" if path.suffix == ".gli" else "pool")


class Fault(Exception):
    """A demanded operation failed after structural validation."""


def apply(op, args, writes):
    if op == "WriteLine":
        writes.append(args[0])
        return 0
    if op == "Concat":
        value = args[0] + args[1]
        if len(value.encode("utf-16-le")) // 2 > UNITS:
            raise Fault("InvalidValue")
        return value
    if op == "Length":
        return len(args[0].encode("utf-16-le")) // 2
    if op == "CodePointCount":
        return len(args[0])
    if op == "CodePointAt":
        if not 0 <= args[1] < len(args[0]):
            raise Fault("Bounds")
        return ord(args[0][args[1]])
    if op == "FormatInt":
        return str(args[0])
    if op == "Copy":
        return args[0]
    if op == "Truth":
        return args[0] != 0
    if op == "Flag":
        return int(args[0])
    a, b = args
    if op == "Same":
        return a == b
    if op == "Less":
        return int(a < b)
    if op == "Greater":
        return a > b
    if op == "Div":
        if b == 0:
            raise Fault("DivisionByZero")
        n = (abs(a) // abs(b)) * (-1 if (a < 0) != (b < 0) else 1)
    elif op == "Mul":
        n = a * b
    elif op == "Add":
        n = a + b
    elif op == "Sub":
        n = a - b
    else:
        raise ValueError(f"Unknown instruction {op}")
    if not MIN <= n <= MAX:
        raise Fault("Overflow")
    return n


def run(program, argument):
    """Interpret one validated model independently. Reads are a set of forced sites."""
    validate(program)
    require(number(argument), "Expected an i32 input")
    steps, cache, reads, writes = program["steps"], {}, [], []

    def settle(slot):
        if slot not in cache:
            try:
                cache[slot] = evaluate(steps[slot - 1]), None
            except Fault as issue:
                cache[slot] = None, str(issue)
        value, failure = cache[slot]
        if failure:
            raise Fault(failure)
        return value

    def settle_all(slots):
        # Strict siblings and completion roots all settle. Report the first
        # failure in the declared order, even if later siblings succeed.
        values, first = [], None
        for slot in slots:
            try:
                values.append(settle(slot))
            except Fault as issue:
                first = first or issue
        if first:
            raise first
        return values

    def evaluate(s):
        if "previous" in s:
            settle(s["previous"])
        for guard in s.get("guards", ()):
            if bool(settle(abs(guard))) != (guard > 0):
                return None
        settle_all(s.get("after", ()))
        op = s["op"]
        if op == "Parameter":
            return argument
        if op == "Text":
            reads.append(s["id"])
            return s["value"]
        if op == "Const":
            return s["value"]
        inputs = s["inputs"]
        if op == "Select":
            return settle(inputs[1] if settle(inputs[0]) else inputs[2])
        if op == "Require":
            if not settle(inputs[0]):
                raise Fault("Contract")
            return settle(inputs[1])
        return apply(op, settle_all(inputs), writes)

    result = dict(input=argument, writes=writes, reads=reads)
    try:
        result["exit"] = settle_all([program["result"], *program["complete"]])[0]
    except Fault as issue:
        result["failure"] = str(issue)
    reads.sort()
    return result
