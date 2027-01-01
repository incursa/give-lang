# Archived calendar comparison

This preserves the control runs made before the shift to language design. Replay with `python3 -B Benchmarks/CivilControls/retest.py` from the checkout root. No new timing or installed native tools are required to replay the [archive](evidence.json.gz). The [protocol](Protocol.md) freezes order, work, ratios and checks. The optional `shape.py` requires the original ARM64 binaries, matching symbol bundle and Apple developer tools.

| Input | Give AOT vs C | Give AOT vs C# AOT | Give AOT vs native array function from AOT caller |
| --- | ---: | ---: | ---: |
| Valid | 1.993× | 1.114× | 1.523× |
| Mixed | 2.032× | 1.102× | 1.443× |

These are elapsed time ratios, lower is better. The mixed case took 4.885 ns per query for Give, 4.441 for C# and 2.402 for C. Changing the caller and data representation changes the size of the gap. These runs do not isolate a particular language rule, branch or instruction. Medians of paired ratios can differ from ratios of pooled medians. There are 21 untimed checks and 112 measured launches on one machine with the same b43f9c7 candidate as [MatchedDelta](../MatchedDelta/).
