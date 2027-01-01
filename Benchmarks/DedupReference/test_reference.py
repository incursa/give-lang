"""Second pass. Run after prepare or all. Only generated test data used here."""
import hashlib
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

sys.dont_write_bytecode = True
from run import WORK, verify


def literal(data):
    return struct.pack("<BQ", 1, len(data)) + data


class ReferenceChecks(unittest.TestCase):
    def test_framing_and_references(self):
        # These encodings are deliberately made without the upstream writer.
        a = b"abc"
        head = struct.pack("<IB", 123456, 2)
        ref = struct.pack("<BQ", 0, 20) + hashlib.sha1(a).digest()
        correct = head + literal(a) + ref
        self.assertEqual(verify(a*2, correct)["duplicates"], 1)
        invalid = [correct[1:], correct[:-1], correct + b"x", correct[:-1] + b"!",
                   head + ref + literal(a), head + literal(a)*2,
                   head + literal(a), head + literal(b"xyz") + ref,
                   head + literal(b""), head + b"\x02" + literal(a)[1:],
                   head[:-1] + b"\x01" + correct[5:]]
        for stream in invalid:
            with self.subTest(stream=stream), self.assertRaises(ValueError):
                verify(a*2, stream)

    def test_zlib_framing(self):
        raw = b"test"
        block = zlib.compress(raw)
        header = struct.pack("<IB", 123456, 0)
        self.assertEqual(verify(raw, header + literal(block))["chunks"], 1)
        for bad in (block[:-1], block + b"x", block*2, zlib.compress(raw*2), b"wrong"):
            with self.subTest(bad=bad), self.assertRaises((ValueError, zlib.error)):
                verify(raw, header + literal(bad))

    def test_lossless_different_cuts(self):
        head = struct.pack("<IB", 123456, 2)
        one = verify(b"abc", head + literal(b"abc"))
        two = verify(b"abc", head + literal(b"a") + literal(b"bc"))
        self.assertNotEqual(one["decisions_sha256"], two["decisions_sha256"])

    def test_window_and_final_tail(self):
        # All-zero windows cut at the first possible byte. 65 includes a
        # duplicate 32-byte window and an independent one-byte final literal.
        with tempfile.TemporaryDirectory(dir=WORK) as work:
            root = Path(work)
            for length in (1, 31, 32, 33, 64, 65):
                raw = bytes(length)
                (root / "input").write_bytes(raw)
                expected = bytearray()
                for offset in range(0, length, 32):
                    chunk = raw[offset:offset+32]
                    expected.extend(len(chunk).to_bytes(8, "little"))
                    expected.append(int(offset == 0 or len(chunk) < 32))
                    expected.extend(hashlib.sha1(chunk).digest())
                stream = subprocess.check_output([WORK / "bin/kernel", "input", "1"],
                                                 cwd=root, timeout=10)
                self.assertEqual(stream[16:], expected)
                for variant, codec in (("serial", "none"), ("pthreads", "gzip")):
                    with self.subTest(length=length, variant=variant):
                        subprocess.run([WORK / "bin" / variant, "-c", "-w", codec,
                                        "-i", "input", "-o", "out"], check=True,
                                       cwd=root, timeout=10, stdout=subprocess.PIPE)
                        stats = verify(raw, (root / "out").read_bytes())
                        self.assertEqual(stats["decisions_sha256"], hashlib.sha256(expected).hexdigest())


if __name__ == "__main__":
    unittest.main()
