# Target-dependent Quote result

[Slot 20 report](../Slot20.md) · [Raw observations](../slot20.json.gz) · [Separate routing and context checks](README.md)

**Every completed and denied process pair improved against seq.** All four cells passed the exploratory 5% threshold. For three completed providers, the candidate took 61.35 ns per request on JIT and 62.20 ns on Native AOT, about 0.787× and 0.956× matched C# respectively. The one-provider denial took 0.650× and 1.022× matched C#. Direct C# remained faster in all cases and omits callback isolation and normalization.

**Held JIT showed no clear change.** Only five of twelve pairs improved. The paired change was +0.11% [−0.80%, +0.47%], with opposite signs by launch order. Held AOT improved in all twelve pairs, median −4.55% [−5.63%, −3.53%]. Its median fell short of the 5% screening threshold. Both remained slower than matched C# on held requests, by about 9% and 4% respectively.

All arms used approximately zero managed bytes per request for denial and 216 for three completed providers. Held Give fell from 520 to 440 B per request on both targets, 24 B below matched and 136 B above direct. These process counters include the harness.

All C# control medians stayed within 1.72% of their corresponding baselines. Direct JIT denial and ready intervals excluded zero change. Both JIT held controls and all three matched AOT controls changed direction with order. The estimates apply to one host with stable test providers and a single in-flight request. The paired comparison covers the complete stack against seq. It cannot isolate the runtime selection cost or establish causality by subtracting earlier slots.

The clean diagnostic build reproduced both archived stack reports byte for byte. These untimed checks run separately from the immutable driver. The assembly used the same external artifacts layout as the seq arm.
