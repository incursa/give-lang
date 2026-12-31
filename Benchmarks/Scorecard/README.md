# Give benchmark scorecard

Build a single offline HTML file from the repository root with Python 3.10 or later. Use a new output filename each time.

```sh
mkdir -p tmp
python3 -B Benchmarks/Scorecard/build.py tmp/performance.html
python3 -B Benchmarks/Scorecard/test_scorecard.py
```

Open the file in a browser. Choose the deployment that colors the whole row, filter by clock or test name, and click a test for its work, revision, range and sample count. Export the visible rows as CSV. No web requests or benchmark launches occur.

The [default snapshot](8e79f30.json) and [additional samples](more/) cover 38 comparisons on one Apple M4 Pro at revision 8e79f30. All three timing columns show medians. Each arm has nine measurements after one checked discard. The 11 additions use whole processes. Click a new row to see its work counters. Use the Additional workloads filter to isolate these rows.

| Additional process medians in ms | Reference | Give CIL JIT | Give Native AOT |
| --- | ---: | ---: | ---: |
| ripgrep, match in first block | 8.658 | 35.982 | 9.234 |
| DuckDB, four CSV partitions | 93.691 | 34.432 | 11.050 |
| UTS T1, irregular tree | 314.347 | 723.794 | 726.507 |
| fclones, medium | 501.029 | 315.676 | 232.490 |
| Dense, local C++ control | 3.908 | 46.719 | 20.555 |

[Search](../Ripgrep/) exercises skipping the second block. Give reads 4 MiB for first-block hits and 8 MiB for late hits or misses. The reference reports matching paths only. [Rollup](../Rollup/) includes Python import, DuckDB startup and SQL planning against specialized generated rules and host CSV grouping. [The other three comparisons](../ScoreMore/) use different tree traversal, hashing providers or reporting paths. These are end-to-end workloads. Refer to each protocol before attributing differences to a language or runtime.

### Earlier four-suite baseline

The earlier [capture](421ddd1.json) comes from revision 421ddd1 on an Apple M4 Pro. The [lab driver](../ScoreCapture/) checked 470 fresh processes, including one discard and nine timed launches in each of 47 configurations. The report compares 27 selected combinations of test, strategy, worker budget and timing boundary. It retains the other controls in the data. Different schedules can reuse a reference. Encoder and process clocks can describe the same launch. Do not aggregate rows into a speedup.

| Median elapsed time in ms | Reference | Give CIL JIT | Give Native AOT |
| --- | ---: | ---: | ---: |
| PARSEC simdev, pthread cuts, cooperative encoder | 11.652 | 18.210 | 4.638 |
| PARSEC mixed 8 MiB, pthread cuts, cooperative encoder | 21.26 | 41.85 | 28.32 |
| BOTS N12, two workers, search | 76.41 | 119.72 | 129.91 |
| BOTS N12, two workers, process | 81.48 | 155.36 | 138.87 |
| FFmpeg gray8 black frames, process | 51.73 | 31.17 | 7.61 |
| jq full reduction, process | 259.46 | 39.23 | 14.12 |
| jq first ten matches, process | 3.43 | 32.18 | 8.18 |

Green means more than 10% less elapsed time than the reference. Yellow covers ±10% including both endpoints. Red means more than 10% more time. A missing result stays gray. Variable samples carry an asterisk if the sample standard deviation exceeds 10% of the mean or the range exceeds 25% of the median. These are descriptive bands on a shared machine. The older controls come from [the public subset of 23d51f5](../History/baselines/23d51f5-public.json) and have separate protocol and deployment settings.

PARSEC uses matching archives and decisions per cut policy. The native parallel version has eight pipeline threads plus a coordinator. Give counts the caller toward its limit of eight. BOTS and Give solve the same boards with different task partitions. FFmpeg handles demux and metadata for raw video. Give specializes the segment plan. jq handles JSON. Give reads the entire file and uses a signed integer decoder. Equal outputs permit comparing these application paths. They cannot isolate the cost of the language, compiler or scheduler.

## Track a new revision

Run and verify a new capture using the [lab instructions](../ScoreCapture/README.md). Keep its raw evidence and the exact archive. From a checkout with the same driver, use the resulting compact report.

```sh
python3 -B Benchmarks/Scorecard/build.py --score tmp/scorecard.json tmp/new.html
python3 -B Benchmarks/Scorecard/compare.py tmp/scorecard.json > tmp/deltas.json
```

The second command compares each engine against itself at the earlier revision across 85 clocks, including native and C# controls. Override the starting capture with `--base FILE`. A positive change means more elapsed time. The comparator refuses mismatched recorded host, runtime, tool versions, top-level driver pins, work, input, cut policy, clock or configuration. It calls out variable results first and flags other changes beyond ±10% for review. Rerun unexpected changes under controlled conditions. Compare the raw command lines and binary and driver hashes before attributing a change. Summary validation cannot reproduce the independent output checks without raw evidence. The [survey history](../History/) covers additional workloads and its own compatibility checks.

To compare all 118 measurements, supply the corresponding additional captures from the same new revision. Use fresh files for each driver.

```sh
python3 -B Benchmarks/Scorecard/compare.py tmp/scorecard.json --base Benchmarks/Scorecard/8e79f30.json --more tmp/controls.json --more tmp/rollup.json --more tmp/ripgrep.json > tmp/all-deltas.json
```

Repeat `--base-more` to replace the checked-in additional baseline. The same `--more` arguments work with `build.py --score`. The additional compact files check CPU, revision, measurement boundary, input identity, reference, work, notes and sample counts. They omit some environment details. Review driver and tool versions in the raw evidence before concluding that a change is a regression.
