"""Finite host experiment for a pull stream. Gates control settlement, never sleeps."""
import asyncio

from contract import Binding, Identity, Method, Requirement, Value, check


STREAM = Requirement((
    Method("NextLength", (), "int?", "ordered", "ordered", "stream", ("cursor",), "exclusive"),
    Method("Fill", ("span<byte>",), "unit", "ordered", "ordered", "stream", ("cursor",), "exclusive",
           frozenset({"scoped"})),
    Method("Close", (), "unit", "ordered", "ordered", "stream", ("cursor",), "exclusive"),
), interface=Identity("PullStream"), session=True)


class Cursor:
    def __init__(self, scenario):
        self.scenario = scenario
        self.scope = Identity("stream")
        self.session = asyncio.Lock()
        self.reading = asyncio.Event()
        self.closing = asyncio.Event()
        self.release = asyncio.Event()
        self.events = []

    def contract(self):
        return Value(tuple(Binding(m, self.scope, "joined", "propagate") for m in STREAM.methods),
                     interfaces=(STREAM.interface,), session=True)

    def next_length(self):
        self.events.append("size")
        return None if self.scenario in ("eof", "close-failure") else 1

    async def fill(self, destination):
        self.events.append("fill")
        self.reading.set()
        if self.scenario == "cancel":
            await asyncio.Future()  # The driver cancels precisely this pending fill.
        if self.scenario in ("read-failure", "both-fail"):
            raise ValueError("fill")
        destination[0] = 42

    async def close(self):
        self.events.append("close")
        self.closing.set()
        await self.release.wait()
        self.events.append("cleaned")
        if self.scenario in ("close-failure", "both-fail"):
            raise OSError("close")


async def take(cursor, count):
    issues = check(STREAM, cursor.contract())
    if issues:
        raise TypeError(issues)
    items = []
    async with cursor.session:
        try:
            for _ in range(count):
                size = cursor.next_length()
                if size is None:
                    break
                if size != 1:
                    raise ValueError("Out of credit")
                with memoryview(bytearray(size)) as destination:
                    await cursor.fill(destination)
                    items.append(destination[0])
        finally:
            await cursor.close()
    return items


async def exercise():
    results = []
    for case, count, expected in (
            ("no-demand", 0, []), ("take-one", 1, [42]), ("eof", 2, []),
            ("cancel", 1, "cancelled"), ("read-failure", 1, "fill"),
            ("close-failure", 1, "close"), ("both-fail", 1, "fill+close")):
        cursor = Cursor(case)
        task = asyncio.create_task(take(cursor, count))
        if case == "cancel":
            await cursor.reading.wait()
            task.cancel()
        await cursor.closing.wait()
        if task.done() or not cursor.session.locked():
            raise AssertionError(f"{case} released before cleanup")
        cursor.release.set()
        try:
            actual = await task
        except asyncio.CancelledError:
            actual = "cancelled"
        except ValueError as error:
            actual = str(error)
        except OSError as error:
            prior = error.__context__
            actual = f"{prior}+{error}" if prior else str(error)
        expected_events = ["size"] if count else []
        if count and case not in ("eof", "close-failure"):
            expected_events.append("fill")
        expected_events += ["close", "cleaned"]
        if cursor.events != expected_events or cursor.session.locked() or actual != expected:
            raise AssertionError((case, cursor.events, actual))
        results.append(dict(case=case, events=cursor.events, outcome=actual))
    return results
