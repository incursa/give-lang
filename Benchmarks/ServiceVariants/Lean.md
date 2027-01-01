# Single-frame sequence tradeoff

[Slot 14 report and replay](Slot14.md) · [Protocol](Protocol.md)

**Keep the completed path in the decision.** Paired batch time increased for both denied and fully completed requests on both deployments. Ready JIT rose 48.16% and ready Native AOT 13.39%. Denied JIT rose 24.26%. Denied AOT rose 4.21% with the exploratory interval extending to +7.06%. This last case misses the 5% screening threshold but cannot exclude a material slowdown. Order groups agree on direction for all six Give cells. The two C# AOT denial controls changed direction with order.

**Suspended lookup** improved by 13.48% JIT and 13.29% Native AOT against seq. The held service took about 0.94× matched C# and 1.82–1.85× direct C#. The direct AOT held control itself moved +1.65% [+0.85%, +3.01%]. The held path went from about 520 to 312 managed bytes per request, roughly 8 above direct and 152 below matched. Denied and ready allocations were unchanged to a whole byte. No old provider, observer or driver has been replaced to obtain either result.

The candidate overlays seq, trace07 and lean01 in that order. It includes its own provider activation and a struct that retains the pending operation. No separate activation or guard overlay is present. The untraced runtime protocol uses SequenceRead, so keep the emitted assembly with its matching runtime. Quote's exported API and inspected plan match trace07. The traced and untraced tests covered 8,192 quotes, directory reentry and pending binary fault and cancellation. Separately the 80 callback observations matched seq and lifetime probes retained zero targets across all four settings.

An incomplete lookup with explicit release demonstrates suspension without an imposed network delay. These measured inputs do not force a change of execution context. The experiment compares complete implementations. It cannot price an individual transfer, explain a slowdown from generated instructions alone, or forecast a mixed production workload.
