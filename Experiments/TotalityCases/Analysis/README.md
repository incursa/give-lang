# Checked division study

This experiment asks whether a public entry succeeds on **every input
the caller admits**. It reads an ordinary verified Give entry package.
It neither rewrites source nor changes execution. It uses no entry names
or compiler proof summaries to decide arithmetic safety.

From a checkout with Python 3.10+, .NET 10 and the parent TotalityCases
fixtures, run the offline suite and then try two queries.

```sh
d=Experiments/TotalityCases/Analysis
python3 -B "$d/check.py"
work=$(mktemp -d)
./give package "$d/Ratios.gv" > "$work/ratios.json"
dotnet "$d/bin/Release/net10.0/DivisionStudy.dll" "$work/ratios.json" <<'JSON'
{"entry":"Ratios.Almost","domain":[[[-2147483648,2147483647],[-2147483648,2147483647]]]}
{"entry":"Ratios.Forward","domain":[[[-2147483648,2147483647],[-2147483648,-2]],[[-2147483647,2147483647],[-1,-1]],[[-2147483648,2147483647],[1,2147483647]]]}
JSON
```

Each input line names an exported entry and supplies a nonempty union of
boxes. Each box gives one inclusive [low, high] integer range per argument
in declaration order. A Boolean uses 0 for false and 1 for true. A
nullary entry uses `[[]]`. The optional `budget` is a per-query work limit.
A malformed package is a load error. Unsupported queries return `unknown`.

The first query replays overflow on (−2147483648, −1). Avoiding zero alone
leaves this counterexample. The second proves success under the supplied
three alternatives. They include every valid divisor except zero, excluding
−1 only when the dividend is the minimum. With the first query's unrestricted
domain, Forward instead has a contract failure in a private helper.

## Reading the evidence

* **proved** means the abstract checks succeeded for a partition of every
  supplied alternative. Each leaf identifies its zero-based source box,
  closed input ranges, a result enclosure and the set of demanded arithmetic
  and requirement sites. The check uses the original domain throughout.
  A source `requires` is an obligation that can fail. It never silently
  restricts the domain.
* **witness** gives typed arguments and a failure reproduced by
  `EntryRunner.RunChecked`. The site identifies the analysis prediction.
  Replay checks the failure kind, without instrumenting the runner for
  the instruction location.
* **unknown** gives a reason. An incomplete cover, an unresolved or
  unsupported operation, a replay mismatch or exhausted fuel cannot grant
  success. A narrower contract requires a new, explicit caller decision.

## Argument and limits

Each demanded slot has a signed interval, with Boolean values represented
by 0 and 1. Direct argument identities survive copies and parameter passing.
The evaluator caches per invocation, follows guards and successful
predecessors, and requests only the selected arm. Calling a helper passes
references back to the caller's slots. An ignored argument can contain a
failing quotient. When a decision is ambiguous, split an input at the
relevant value or at a midpoint and restart from the root. This preserves
branch correlations through repeated reads and calls. It can be expensive
for relations between two varying arguments.

The cuts are disjoint and exhaustive within each parent. The analyzer
checks the resulting cardinality per original box with arbitrary precision.
Integer addition and subtraction use widened endpoints. Division rejects
zero and the minimum divided by −1 before computing the four endpoint
quotients. With a denominator of fixed sign the real ratio takes its extrema
at corners and truncation toward zero preserves their ordering. No finite
sampling licenses an unexamined interval.

The supported closure has one root per body, pure acyclic calls, signed
32-bit and Boolean slots, constants, copies, comparisons, Boolean conversions,
guards, selects, requirements, addition, subtraction and division. The
whole reachable closure must fit, even dormant operations. Multiple roots,
providers, linked scalar libraries, loops, products, recovery, other widths
and multiplication are outside this study. Assume the checked package reader
and runner semantics, ordinary runtime resources, no cancellation, and no
execution quotas beyond the study's replay meter.

Limits are 16 inputs, 64 boxes and demand depth 128. Default fuel is 50,000
and the maximum is 500,000. Preflight charges each reachable step. Analysis
charges each box and demand, including cache hits. Replay can reserve only
the remaining slots. These counts exclude package reading, linking, query
parsing and reporting.

The suite checks 25 targeted queries and 12 whole integer domains. For each
of the 12 cases it also checks all pairs from −3 through 3 plus both signed
endpoints on each axis, 972 comparisons with the checked host. Python checks
leaf containment, disjointness and volume independently, and compares sampled
output bounds and witnesses to host results. This is a regression study
with a trusted interval implementation. It provides no mechanized soundness
proof or permission to remove runtime checks.
