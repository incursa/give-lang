# Direct provider result and one continuation

[Slot 17 report](Slot17.md) · [Protocol](Protocol.md) · [Raw evidence](slot17.json.gz)

**The candidate improved suspension while regressing fully completed requests.** Held lookup took about 16% less time on JIT and 17% less on AOT than seq. Both deployments fell from 520 to 304 managed bytes, matching direct C# and saving 160 B relative to matched C#. Give took 0.915× matched C# on JIT and 0.887× on Native AOT. The direct C# method remained faster and has weaker isolation and error semantics.

Fully completed requests rose 40.27% on JIT and 6.57% on AOT, with allocations unchanged to whole bytes. Denial rose 16.98% on JIT and fell 6.39% on AOT. All six Give estimates passed the exploratory flag, and both order groups agreed on direction in each case. C# control changes stayed within 2% at the median. Direct JIT denial changed direction with order.

The comparison adds trace07, guard11 and direct17 to seq. It includes no separate activation or lean patch. The guard test adaptation 46d26b04c3e198e9d6b5cf1fe8f5a6555e1e6a749e8cfcc0b25b617335134e93 touches only the probe and is excluded from production pins. The separate probe reports a single guard test, three provider sites and 79 IL operations for Quote.AdvanceUntraced. Each provider helper checks completion and writes the answer or pending operation. The shorter emitted caller does not describe total executed work.

Both arms passed the service controls. Additional checks included 8,192 Quote probes, directory reentry, binary fault and cancellation, 80 callback records per build and zero retained targets in four lifetime configurations. The plan and inspection match the earlier guard pass. The timed held lookup uses explicit release with no artificial context change. No allocation type claims or causal estimates from other slots follow.
