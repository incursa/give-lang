# One Ninja action, two outputs

Run from the repository root on macOS or Linux with Python 3.10+ and an existing Ninja executable. Set `NINJA` to its path when it is outside PATH. The driver also accepts `--ninja PATH`.

```sh
python3 -B Benchmarks/Ninja/multi.py --repeat 6
python3 -B Benchmarks/Ninja/test_multi.py -v
```

No downloads or other build tools are required. The driver prints a unique `tmp/ninja-multi-*/evidence.json` path. The sibling directories retain each generated build tree, action traces and Ninja log. The [original single-output experiment](README.md) is separate.

## What the build does

The [graph](multi.ninja) sends one generated decimal number to a single producer called split. It writes the tens digit to high and the units digit to low. The tens action multiplies high by ten. The ones action copies low. The result action adds both values. Every output contains canonical ASCII decimal and LF. Each [command](multi_action.py) preserves unchanged files and publishes changed files with individual same-directory renames. The split action publishes high before low.

Every row launches a fresh Ninja process targeting result in the same tree. Edits advance the observed source mtime. Each retry clears the environment fault flag and keeps the input and command line unchanged. A fault is an ordinary unsuccessful exit at the specified publication point. The runner checks every exit, including the three expected failures.

| Step | Input | Actions that start | High, low on disk | Result on disk |
| --- | --- | --- | --- | --- |
| Cold fault after high | 12 | split | 1, absent | absent |
| Cold retry | unchanged | all four | 1, 2 | 12 |
| No-op | unchanged | none | 1, 2 | 12 |
| Low only | 13 | split, ones, result | 1, 3 | 13 |
| High only | 23 | split, tens, result | 2, 3 | 23 |
| Spelling change | 023 | split | 2, 3 | 23 |
| Restat no-op | unchanged | none | 2, 3 | 23 |
| Mixed fault after high | 45 | split | 4, 3 | 23 stale |
| Mixed retry | unchanged | all four | 4, 5 | 45 |
| Mixed no-op | unchanged | none | 4, 5 | 45 |
| Pair fault after low | 67 | split | 6, 7 | 45 stale |
| Pair retry | unchanged | all four | 6, 7 | 67 |
| Pair no-op | unchanged | none | 6, 7 | 67 |
| Both digits change | 89 | all four | 8, 9 | 89 |
| Final no-op | unchanged | none | 8, 9 | 89 |

## Checks and observations

The [independent Python oracle](multi_oracle.py) fixes expected file contents, work and fault points without importing the commands. It verifies exact bytes and absence, unchanged inode and mtime, dependency order, concurrent action limits and each action’s event sequence. Siblings may run in either order. The driver also checks new output entries in the tab-separated Ninja log and rejects leftover staging files. It assumes a local filesystem with append writes and sufficient timestamp resolution, and a small log without compaction.

Each history has 26 action starts, 25 skips and 9 blocked consumers. The 23 successful actions generate 30 Ninja log entries because a successful split logs both outputs, including preserved ones. The three failed attempts log neither output. After the mixed fault the disk contains digits from two generations. After the pair fault both digits are current but the join is stale. On retry the producer keeps both digits and Ninja still runs both consumers and the join. Downstream validity depends on the last successful build and which files changed.

[Negative controls](test_multi.py) reject missing events, duplicates, early joins, excess overlap, incorrect log entries, stale bytes and unexpected replacements. A separate generated tree deliberately masks the first-output failure with a shell wrapper. On the tested build the 12 → 89 edit then returns success with result 82. The next invocation starts zero actions and retains 82. The byte oracle rejects both runs.

A Give implementation should distinguish successful action completion, individual file visibility and downstream freshness. A consumer that requires a coherent pair needs a shared publication boundary, such as immutable versioned files selected by one manifest. These observations cover ordinary exits and post-process file state. They do not establish crash durability or atomic visibility across files.

## Measurement scope

The default is four fresh histories per job limit, alternating the order of one and two jobs. Evidence records raw wall and child user/system CPU times in nanoseconds, medians, digests, events and disk states. Timers cover complete processes including Ninja startup, Python commands, filesystem operations and instrumentation. Edits, setup and oracle checks are outside the timer. CPU uses child resource accounting at OS resolution. Peaks cover traced command intervals. There is no affinity or cache reset.

This is an exploratory whole-process test of real [Ninja](https://github.com/ninja-build/ninja) on an original synthetic graph. The tested Apache-2.0 tool reports `1.13.0.git.kitware.jobserver-pipe-1`. No upstream code, binary or input data is bundled. The experiment includes no Give execution or matched kernel timing.
