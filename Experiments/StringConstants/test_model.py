# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Literal conformance with no compiler, runtime or project files required."""
from copy import deepcopy
import json
from pathlib import Path
import unittest

from model import (ARTIFACT, MAX, PAYLOAD, compact, decode, listing,
                   parse, read, run, validate)


def greeting():
    return read(Path(__file__).parent / "examples/Greeting.glt")


def text_program(*values):
    # Only the first payload has a consumer. Others must still be checked.
    p = greeting()
    for value in values[1:]:
        p["steps"].append(dict(id=len(p["steps"]) + 1, op="Text", type="text", value=value))
    p["steps"][1]["value"] = values[0]
    return p


class Cases(unittest.TestCase):
    def roundtrip(self, program, argument=0):
        text = listing(program)
        expected = run(program, argument)
        for kind in ("inline", "pool"):
            data = compact(program, kind)
            decoded = decode(data, kind)
            self.assertEqual(decoded, program)
            self.assertEqual(listing(decoded), text)
            self.assertEqual(data, compact(parse(text), kind))
            self.assertEqual(run(decoded, argument), expected)
        return expected

    def test_independent_greeting(self):
        # Explicit bytes for the whole program. Entry, four slots, one write
        # and distinct exit and completion roots are all part of the fixture.
        entry = b"\x0dGreeting.main"
        value = b"\x0cHello, \xf0\x9f\x8c\x8d!"
        slots = b"\x04\x00\x42"
        end = b"\x0a\x02\x01\x00\x04\x01\x03"
        p = greeting()
        for kind, expected in [
            ("inline", b"GLT\x00I" + entry + slots + value + end),
            ("pool", b"GLT\x00P" + entry + b"\x01" + value + slots + b"\x00" + end)
        ]:
            self.assertEqual(compact(p, kind), expected)
            self.assertEqual(decode(expected, kind), p)
            for i in range(len(expected)):
                with self.assertRaises(ValueError):
                    decode(expected[:i], kind)
            with self.assertRaises(ValueError):
                decode(expected + b"\x00", kind)
        self.assertEqual(self.roundtrip(p), dict(input=0, writes=["Hello, 🌍!"], reads=[2], exit=0))

    def test_unicode_values(self):
        for s in ("", "\0", "\n\r\t\"\\", "Ω", "\u007f\u0080\u07ff\u0800", "\ud7ff\ue000",
                  "\ufeff", "\uffff", "\u0085\u2028\u2029", "e\u0301", "é", "Ω🦉", "\U0010ffff", "👩🏽‍💻"):
            p = text_program(s)
            self.assertEqual(self.roundtrip(p)["writes"], [s])
            self.assertEqual(parse(json.dumps(p, ensure_ascii=True).encode()), p)
            self.assertEqual(len(listing(p).decode().splitlines()), len(listing(greeting()).decode().splitlines()))
        self.assertNotEqual(compact(text_program("é"), "pool"), compact(text_program("e\u0301"), "pool"))

    def test_occurrences(self):
        p = text_program("x", "x")
        p["steps"].append(dict(id=6, type="int", op="WriteLine", inputs=[5], previous=3))
        p["complete"] = [6]
        self.assertEqual(self.roundtrip(p), dict(input=0, reads=[2, 5], writes=["x", "x"], exit=0))
        p["steps"][-1]["inputs"] = [2]
        self.assertEqual(self.roundtrip(p), dict(input=0, reads=[2], writes=["x", "x"], exit=0))
        p["steps"][4]["value"] = "\ud800"
        with self.assertRaisesRegex(ValueError, "surrogate"):
            run(p, 0)

    def test_pool_tradeoff(self):
        # Decoded payload sizes, including all uses, stay identical across modes.
        for n in (0, 1, 2, 3, 127, 128, 129, 4096):
            value = "x" * n
            same, unique = text_program(value, value), text_program(value, value + "y")
            self.roundtrip(same)
            self.roundtrip(unique)
            self.assertEqual(len(compact(same, "inline")) - len(compact(same, "pool")),
                             (1 if n < 128 else 2) + n - 3)
            self.assertEqual(len(compact(unique, "pool")) - len(compact(unique, "inline")), 3)
        # Multiple one- and two-byte indexes, including the first index of 128.
        self.roundtrip(text_program(*(str(i) for i in range(253))))

    def test_resource_limits(self):
        self.assertEqual(self.roundtrip(text_program("a", "💡" * ((PAYLOAD - 1) // 4) + "xyz"))["reads"], [2])
        for p in (text_program("a" * (PAYLOAD + 1)), text_program("💡" * (PAYLOAD // 4), "a"),
                  text_program("x" * (PAYLOAD // 2 + 1), "x" * (PAYLOAD // 2 + 1))):
            with self.assertRaisesRegex(ValueError, "UTF-8 bytes"):
                run(p, 0)
        with self.assertRaisesRegex(ValueError, "256"):
            validate(text_program(*[""] * 254))
        with self.assertRaisesRegex(ValueError, "16 MiB"):
            parse(b" " * (ARTIFACT + 1))

    def test_pool_integrity(self):
        prefix = b"GLT\x00P\x0dGreeting.main"
        one = b"\x01x"
        tail = b"\x04\x00\x42\x00\x0a\x02\x01\x00\x04\x01\x03"
        for corrupt in (
            prefix + b"\x00" + tail,
            prefix + b"\x01" + one + tail[:3] + b"\x01" + tail[4:],
            prefix + b"\x02" + one + one + tail,
            prefix + b"\x02" + one + b"\x01z" + tail,
            prefix + b"\x02" + one + b"\x01z" + tail[:3] + b"\x01" + tail[4:],
            prefix + b"\x01\x81\x00x" + tail,
            prefix + b"\x80\x80\x80\x80\x80\x00",
            prefix + b"\x01\xff\xff\xff\xff\x0f",
            prefix + b"\x01" + one + tail[:-1] + b"\x02"
        ):
            with self.assertRaises(ValueError):
                decode(corrupt, "pool")
        # A single stored string cannot evade the aggregate bound by being
        # addressed twice. The second occurrence is unreachable on every input.
        p = text_program("a" * (PAYLOAD // 2), "a" * (PAYLOAD // 2))
        raw = compact(p, "pool")
        self.assertIn(b"\x80\x80\x20a", raw)
        with self.assertRaisesRegex(ValueError, "budget"):
            decode(raw.replace(b"\x80\x80\x20a", b"\x81\x80\x20aa", 1), "pool")

    def test_bad_unicode(self):
        for escaped in (br'"\ud800"', br'"\udc00"', br'"\ud800z"', br'"\u123"', br'"\q"', b'"\0"'):
            with self.assertRaises(ValueError):
                parse(listing(text_program("ok", "unused")).replace(b'"unused"', escaped))
        for bad in (b"\x80", b"\xc0\x80", b"\xe2\x82", b"\xed\xa0\x80", b"\xf4\x90\x80\x80"):
            for kind in ("inline", "pool"):
                raw = compact(text_program("ok", "#" * len(bad)), kind)
                with self.assertRaises(ValueError):
                    decode(raw.replace(b"#" * len(bad), bad), kind)

    def test_wrong_contract(self):
        p = greeting()
        for key, value in (("profile", "give.entries.v1"), ("entry", "bad"), ("complete", []),
                           ("complete", [True]), ("result", True), ("result", 2), ("unexpected", 1)):
            with self.assertRaises(ValueError):
                validate({**p, key: value})
        for slot, key, value in ((1, "value", False), (2, "type", "int"), (2, "value", 0),
                                 (2, "guards", [2]), (2, "guards", [-1]), (2, "after", [1, 1]),
                                 (2, "inputs", [1]), (2, "previous", 1), (2, "op", "Const"),
                                 (3, "inputs", [1]), (3, "inputs", [4]), (3, "previous", 3),
                                 (4, "value", MAX + 1), (4, "value", 1.0), (4, "op", "call.Unknown")):
            q = deepcopy(p)
            q["steps"][slot - 1][key] = value
            with self.assertRaises(ValueError):
                run(q, 0)
        with self.assertRaises(ValueError):
            parse(listing(p).replace(b'"result":', b'"result": 4, "result":'))
        for kind in ("inline", "pool"):
            raw = compact(p, kind)
            for changed in (raw.replace(b"GLT", b"GML"), raw[:3] + b"\x01" + raw[4:],
                            raw.replace(b"\x04\x00\x42", b"\x04\x00\x7f")):
                with self.assertRaises(ValueError):
                    decode(changed, kind)

    def test_independent_drain(self):
        p = greeting()
        p["steps"].extend([
            dict(id=5, op="Const", type="int", value=1),
            dict(id=6, op="Div", type="int", inputs=[5, 4]),
        ])
        p["result"] = 6
        self.assertEqual(self.roundtrip(p), dict(input=0, failure="DivisionByZero", reads=[2], writes=["Hello, 🌍!"]))
        q = deepcopy(p)
        q["steps"].extend([
            dict(id=7, op="Text", type="text", value="late", after=[6]),
            dict(id=8, op="WriteLine", type="int", inputs=[7], previous=3),
        ])
        q.update(result=4, complete=[8])
        self.assertEqual(self.roundtrip(q), dict(input=0, failure="DivisionByZero", reads=[2], writes=["Hello, 🌍!"]))


if __name__ == "__main__":
    unittest.main()
