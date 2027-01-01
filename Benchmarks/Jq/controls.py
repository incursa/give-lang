"""Separate finite controls. Malformed and overflow probes never enter timed inputs."""


def cases():
    yield "empty", b""
    yield "no_hits", b"-2147483648\n-1\n333336\n715827882\n"
    yield "boundaries", b"-1\n0\n1\n2\n3\n333334\n333335\n333336"
    yield "crlf", b"3\r\n0\r\n-4\r\n"
    yield "order", b"-100000\n500000\n1\n" * 9 + b"7\n200000\n"
    # Nine survivors in block one. A global prefix gets exactly one more.
    yield "cross_block", b"10\n" * 9 + b"-100000\n" * 131072 + b"100\n" * 15


def probes():
    # label, input, mode, jq result, Give result. None means failure before publication.
    for label, data, result in [
            ("negative_zero", b"-0\n", -13), ("fraction", b"1.0\n", -7),
            ("exponent", b"1e0\n", -7), ("two_values", b"1 2\n", -8),
            ("whitespace", b" 1\n", -7), ("outside_int32", b"2147483648\n", 0)]:
        yield label, data, "full", result, None
    # Give wraps both multiplications. jq rejects the unwrapped value at filter two.
    yield "map_wrap", b"1073741824\n", "full", 0, 2147483635
    good = b"-1\n500000\n1\n"
    yield "bad_before_tenth", good * 9 + b"@\n", "take10", None, None
    yield "bad_after_tenth", good * 10 + b"@\n", "take10", -70, -70
    yield "bad_full", good * 10 + b"@\n", "full", None, None
