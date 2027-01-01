"""Ninja action with two separately published outputs and explicit fault points."""
import os
from pathlib import Path
import sys


def record(*fields):
    line = (" ".join(fields) + "\n").encode("ascii")
    with open(os.environ["MULTI_EVENTS"], "ab", buffering=0) as log:
        if log.write(line) != len(line):
            raise OSError("incomplete event")


def publish(name, value):
    target = Path(name)
    data = f"{value}\n".encode("ascii")
    if target.exists() and target.read_bytes() == data:
        record(action, "kept", name)
    else:
        staging = target.with_suffix(".new")
        staging.write_bytes(data)
        staging.replace(target)
        record(action, "wrote", name)


separator = sys.argv.index("--")
outputs = sys.argv[1:separator]
action = "split" if outputs == ["high", "low"] else outputs[0]
record(action, "start")
inputs = [int(Path(path).read_bytes()) for path in sys.argv[separator + 1:]]
if action == "split":
    number, = inputs
    if not 0 <= number < 100:
        raise ValueError("expected a two-digit nonnegative integer")
    for output, digit in zip(outputs, divmod(number, 10)):
        publish(output, digit)
        if os.environ.get("MULTI_STOP") == output:
            record(action, "fault", output)
            sys.exit("injected after " + output)
elif action == "tens":
    publish(action, 10 * inputs[0])
elif action == "ones":
    publish(action, inputs[0])
elif action == "result":
    publish(action, sum(inputs))
else:
    raise ValueError("unexpected action")
record(action, "done")
