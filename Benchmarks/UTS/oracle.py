"""Independent, untimed Python check of tree contents. No upstream files required."""
import hashlib
import json
import math


def walk(seed):
    root = hashlib.sha1(seed.to_bytes(20, 'big')).digest()
    stack = [(root, 0)]
    nodes = leaves = depth = total = 0
    while stack:
        state, level = stack.pop()
        nodes += 1
        depth = max(depth, level)
        total += int.from_bytes(state[:8], 'big')
        u = (int.from_bytes(state[16:], 'big') & 0x7fffffff) / 2**31
        if seed == 19:
            count = min(100, int(math.log1p(-u) / math.log(0.8))) if level < 10 else 0
        else:
            count = 2000 if level == 0 else (8 if u < 0.124875 else 0)
        leaves += count == 0
        for i in reversed(range(count)):
            stack.append((hashlib.sha1(state + i.to_bytes(4, 'big')).digest(), level + 1))
    return nodes, leaves, depth, f"{total % 2**64:016x}"


if __name__ == "__main__":
    result = {"T1": walk(19), "T3": walk(42)}
    if result != {"T1": (4130071, 3305118, 10, "1b0607dd20722ac1"),
                  "T3": (4112897, 3599034, 1572, "30cc16e1abec82e3")}:
        raise ValueError(result)
    print(json.dumps(result))
