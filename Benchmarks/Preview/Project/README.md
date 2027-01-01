# Editing a shared tariff

Generate a synthetic 100,000-line package of 50 Give sources, 25 regional print tariffs and four shipping options per region. Each order pays three cents per sheet and an extra charge on reaching each successive block of twenty sheets. The charge depends on the region and threshold. The last tier starts at 9,600 sheets. Shipping changes at 500 sheets. A record validator rejects orders outside 1 through 10,000. The generator uses multiline conditionals and named subexpressions. There is no appended comment padding.

From the repository root, use Python 3.10+ and .NET 10. The generator expects a new directory.

```sh
mkdir -p tmp
python3 -B Benchmarks/Preview/Project/generate.py tmp/tariffs
./give check --package tmp/tariffs/*.gv
./give package tmp/tariffs/*.gv >tmp/tariffs.json
printf '%s\n' '{"id":"test","entry":"Shops.Zone00.Pickup","args":["20"]}' | ./give serve tmp/tariffs.json
python3 -B Benchmarks/Preview/Project/check.py
```

Expect `"63"`. Twenty sheets cost 60 cents, the first tier adds three cents and pickup is free. Calls stay separate. An entire region has more than 256 slots. No individual definition needs more than 120. The package contains 800 bodies, 74,850 slots and 100 host roots. [The generator](generate.py) is the published source recipe. The [driver](Program.cs) independently sums the applicable fees using modular arithmetic. It tests eight-way concurrent requests, mixed accepted and rejected calls on one runner and the same sources built through the CLI.

The edit changes the private `BaseCost` of Zone00 from 3 to 4 cents. Only the declaration's own namespace rebinds. Every unchanged body retains its identity, all four affected summaries refresh and the other 96 remain identical. An unresolved call must fail. A clean build of the changed source must reproduce exactly the bytes of the incremental result. Reverting the change must recover the original bytes.

`--cold` loads all files in a new process and builds a verified immutable package. Reading and model serialization have separate clocks. `--measure` alternates the two immutable source texts in one process. Four unmeasured edits precede 100 measured edits. Warm build time includes parsing changed text, binding and model verification. It excludes file I/O, UTF-16 source creation, serialization and native linking. All samples check the set of rebindings and summary identities. `--check` is the shorter daily conformance run.

[The editor driver](editor.py) opens all 50 files in one real language server and binds their current versions. A trial sends a full invalid buffer, checks the exact source location, repairs it, changes a valid rate and requests completion of an imported record in the client. The four operations have separate round-trip clocks, including serialization, server processing and response parsing. The client rejects stale versions and checks that a failed package cannot supply a navigation target. The desktop UI and rendering are outside the clocks. After the check above, use `python3 -B Benchmarks/Preview/Project/editor.py tmp/tariffs 100` for 100 observations per phase.

Run `python3 -B Benchmarks/Preview/Project/measure.py --out tmp/editor.json` for the full timing pass. It starts a fresh process for each of 100 cold builds after one excluded build, then measures a retained compiler and a separate, retained language server. The report contains the tool versions, source hash, verified model identity, raw times, allocation and per-process peak memory. Use a new output path for each pass.
