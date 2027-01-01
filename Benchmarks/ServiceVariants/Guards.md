# Quote guards and saved state

[Protocol](Protocol.md) · [Slot 12](Slot12.md) · [Slot 13](Slot13.md) · [Earlier trace split](Slot07.md) · [Earlier split with activation](Slot10.md)

Each comparison paired its own 12 fresh blocks against the same seq binaries. The table shows median time changes vs seq, in percent. Negative is faster. Each candidate includes the trace split. Each linked report contains absolute times, paired intervals, controls, process CPU, managed allocation, raw records and replay commands.

| Candidate vs seq | Denied JIT | Ready JIT | Held JIT | Denied AOT | Ready AOT | Held AOT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 07 · trace split | −8.09 | −6.84 | −1.45 | −6.33 | −5.92 | −5.36 |
| 12 · split and guard pass | −15.91 | −10.63 | −3.07 | −14.33 | −9.67 | −6.36 |
| 13 · split, guard pass and activation | −51.18 | −31.98 | +0.58 | −6.78 | −1.69 | −2.40 |

**Slot 12** cleared the 5% flag except for held JIT. On the three-provider completed path, Give took 1.045× the time of matched C# on JIT and 0.954× on Native AOT. The matched AOT held control itself moved −1.55% [−3.05%, −0.14%]. The held AOT interval for Give reached −4.91% at its upper end, so the size of the improvement is uncertain.

**Slot 13** cleared the flag for denied calls on both targets and for ready JIT. Ready took 0.787× matched C# on JIT and 1.045× on Native AOT. The only adverse median was held JIT at +0.58% [−0.45%, +1.60%]. CPU moved −0.56% [−1.05%, +0.69%] there. The direct ready AOT control moved +0.83% [+0.10%, +3.11%] and the matched held AOT control moved −0.92% [−3.39%, −0.06%]. Small effects merit caution. Give odd and even groups agreed on direction in all cells of both slots. Some C# controls changed sign with order.

**Managed allocation during suspension** fell in both comparisons. For a pending lookup, both candidates used about 440 B per request vs 520 B for seq, 304 B for direct and 464 B for matched. That leaves about 136 B over direct and 24 B below matched. Both remained slower than matched on held requests. The completed cases were unchanged to whole bytes at 0 B for denial and 216 B for ready across all arms. Counters include the harness. No object layout or attribution to a particular field follows from these counts.

## Code and controls

Apply the ordered overlays from each report to the same archived source, keeping the [preflight and fixed driver](README.md). For both candidates the guard pass changes the emitted Quote assembly from 69e07702… to f4fce8bf…. The plan hash stays 188a87449ac02fc9cb70ed8d2fc582e1be82058882861cd13eb741b0cd73f623. The public export descriptors and three resume sites remain. In the inspection JSON the saved slot list changes from [1, 2] to [1]. The compiler probes report one guard test each for Advance and AdvanceUntraced. Slot 12 uses the runtime from Slot 07, Slot 13 the runtime from Slot 10. The activation patch is the same 83fa874f… file previously supplied as trace-act10.patch.

Separate preflight checks covered 8,192 quotes per candidate, other guard shapes, reentry, pending binary fault and cancellation, 80 callback parity records per build and lifetime probes with zero retained targets in all four combinations. Slot 13 also passed activation checks. AsyncLocal and synchronization context isolation address CLR interoperability. Timed requests use only unary providers with tracing disabled. Held requires an incomplete lookup and a blocked caller result before explicit release, with no external delay.

Comparisons across slots are descriptive. These pairs do not directly test guards against trace07 or activation against guards. Subtracting independent slot estimates would confound changes in controls, build and host state. Individual clocks are quantized. The exploratory flags refer only to batch time on this host.
