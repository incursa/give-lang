"""Validate and render the shared-descriptor comparison. No service launches."""
from descriptor import HERE, replay
from paired_report import report

SHA = "6803bcc8f531d9bb5f449158230b3ce73019576835b6f633e6f549bbfb745329"
PINS = "9132b610d679a0a0435a914a67ab5acb753abad3cbe6d0784bf6694e53f01755"

if __name__ == "__main__":
    report(HERE / "slot19.json.gz", SHA, PINS, replay, "descriptor", """# Slot 19 · Balance with a shared emitter descriptor

[Protocol and IL check](Descriptor.md) · [Controls](README.md) · [Evidence](slot19.json.gz)

**All 48 Give pairs improved over seq.** Cached time fell 65.81% on JIT and 62.07% on Native AOT. The resulting service took about 1.12× matched C# time, with the same 432 managed bytes per request.

**Held work still costs more than matched C#.** Paired times fell 17.78% JIT and 17.76% Native AOT against seq. Give took 1.542× and 2.232× matched C# time respectively and used 1,464 B, about 432 B above matched and 1,152 B above direct. The [earlier pairFive capture](Slot11.md) recorded 1,544 B held. These comparisons used separate reservations and do not identify the incremental effect of the descriptor.

All 480 probes and 24 full traversals matched the original pair controls. Both providers were admitted, Offset had settled and Asset and the service were pending before release. Direct AOT drifted upward 2.31% cached and 2.02% held. Matched held AOT changed direction with order. Give agreed across order groups. Direct lacks the additional isolation and error handling of the other arms.
""")
