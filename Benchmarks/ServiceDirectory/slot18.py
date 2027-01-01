"""Validate and render Directory observations. No service launches."""
from campaign import HERE, replay
from paired_report import report

SHA = "d38d5a46c4b261645a4506271d18b7f8be84b7c5304a3c787d90f2657ef3a087"
PINS = "e96dcba5ebf62e611929288f60c8b4636153e456b968d1a6e18912d381f50fd3"

if __name__ == "__main__":
    report(HERE / "slot18.json.gz", SHA, PINS, replay, "campaign", """# Slot 18 · Directory with direct provider results

[Protocol](Protocol.md) · [Controls](README.md) · [Evidence](slot18.json.gz)

**Cached JIT slowed 44.20% in the median and all 12 process pairs were slower.** Cached Native AOT improved 4.59%, below the flag threshold. All arms allocated about 72 bytes per cached request. The three callbacks are mandatory and sequential. This reproduces the concern about completed JIT work on a second service without Quote's conditional branch.

**Held requests improved 11.66% JIT and 20.19% Native AOT.** Give used 232 managed bytes per request, down 208 B from seq. This matches the direct C# allocation and is 160 B below matched C#. Give took 0.963× the matched JIT time and 0.856× the matched Native AOT time. Direct C# remained faster and has weaker isolation and error semantics.

All 672 controls and 24 complete traces passed. Each held request required Resolve and the service to remain pending, with Fetch and Badge absent before release. The same production stack as [Slot 17](../ServiceVariants/Direct17.md) ran against the common seq baseline. No median C# change exceeded 2%. Matched cached JIT and direct held AOT changed direction with launch order. Both order groups agreed on direction for all Give cells.
""")
