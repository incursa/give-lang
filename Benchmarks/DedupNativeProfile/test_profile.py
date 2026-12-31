"""Deterministic checks for the clock math, parser and one-bit control."""
from unittest.mock import Mock
import sys
import unittest

sys.dont_write_bytecode = True
from profile_native import analyze, controls, overlap, union


class TraceTests(unittest.TestCase):
    def test_busy_intervals(self):
        self.assertEqual(union([(1, 5), (2, 4), (5, 7), (8, 9)]), [(1, 7), (8, 9)])
        self.assertEqual(overlap([(1, 4), (7, 10)], [(0, 2), (3, 8), (10, 11)]), 3)
        self.assertEqual(overlap([], [(1, 2)]), 0)

    def test_clips_overlap_at_last_compression(self):
        # Synthetic intervals in ns. Two scans overlap on [7, 12), last
        # compression ends at 9. Three ns of overlap remain after it.
        trace = """0 0 0 5 0 2
1 0 2 3 0 1
1 1 4 5 0 1
2 0 4 6 0 32
2 0 6 14 0 32
2 1 7 12 1 32
3 0 6 7 0 1
3 0 14 15 0 0
3 1 12 13 1 0
4 0 7 9 0 1
5 0 9 10 0 1
5 0 15 16 0 1
5 0 16 17 1 1"""
        stats = dict(input_bytes=96, chunks=3, literals=1)
        row = analyze(Mock(read_text=lambda: trace), stats)
        self.assertEqual(row["fine_overlap_ns"], 5)
        self.assertEqual(row["fine_overlap_after_compression_ns"], 3)
        self.assertEqual(row["fine_with_compress_ns"], 2)
        self.assertEqual(row["fine_after_compress"], 2)
        with self.assertRaises(ValueError):
            analyze(Mock(read_text=lambda: trace.rsplit("\n", 1)[0]), stats)

    def test_last_bit(self):
        data = dict(controls())
        a, b = data["batch20"], data["late21"]
        self.assertEqual(a[:-1], b[:-1])
        self.assertEqual(a[-1] ^ b[-1], 1)


if __name__ == "__main__":
    unittest.main()
