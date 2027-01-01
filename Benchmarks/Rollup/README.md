# DuckDB order rollup

This is a one-worker, whole-process comparison for [duckdb-rollup](../Discovery/candidates.json). It measures two deployments of a Give library called by a streaming C# application and a SQL query launched through Python. It includes startup, Python import or runtime initialization, reading four files, grouping, sorting or ordered traversal, writing stdout and exiting. It cannot isolate query speed, compiler throughput or the cost of a single rule.

## Reproduce

Use an isolated checkout on macOS arm64 with the .NET 10 SDK, Apple linker and Python 3.12+. Supply a populated offline NuGet package cache containing the [pinned .NET 10.0.16 archives](../ScoreCapture/packages.json). The publisher checks their hashes, copies archives to a local feed and extracts into a separate local cache. From the repository root, set `CACHE` to the package cache and `REVISION` to the full base revision of the archive.

```sh
python3 -m venv tmp/venv
tmp/venv/bin/python -m pip install --no-cache-dir --no-deps --only-binary=:all: duckdb==2.0.1
sh Benchmarks/Rollup/publish.sh "$CACHE"
driver=Benchmarks/Rollup/run.py
tmp/venv/bin/python -B "$driver" check
tmp/venv/bin/python -B "$driver" measure --revision "$REVISION"
tmp/venv/bin/python -B "$driver" verify
tmp/venv/bin/python -B Benchmarks/Rollup/test_rollup.py -v
```

The reference used the [DuckDB](https://github.com/duckdb/duckdb) Python wheel (MIT), `duckdb-2.0.1-cp312-abi3-macosx_11_0_arm64.whl`, SHA-256 `68ff6c4ff3dda16762019db0591ee775954094c266f99e16212884a4e656009d`. An existing wheel can be installed with `--no-index --no-deps`. No upstream code or data is bundled.

Use `--lock PATH` with `measure` to share an exclusive timing lock across checkouts. The default is `tmp/measure.lock`. A capture replaces [tmp/more.json](../../tmp/more.json) and [raw evidence](../../tmp/rollup/provenance.json). Use separate roots for other drivers. The base revision is supplied by the caller. Source and binary hashes record the overlay. Verification requires the same environment and built artifacts. It regenerates fixture bytes in memory, checks both runtime modes and the matching generated assembly hashes, replays trial order and exact output, and reconstructs the summary. The replay tests also corrupt in-memory copies of output, timestamps, order, input and assembly pins.

## Work split and input

* The generator uses Python seed 3528. Four CSVs each contain 16,384 orders with bucket 0–15, status 0 or 1, quantity 1–8 and cents 1–1,000. The second case replaces the last file with a header-only CSV. SHA-256 covers the four files in argument order, each prefixed by its unsigned eight-byte big-endian length.
* [Give](Orders.msf) returns zero unless status equals one, then returns quantity times cents. Positive inputs make zero an unambiguous rejection. Give also adds the partition subtotals and counts. Both generated methods are pure and inline in the plan. Each launch processes partitions sequentially. There is one Revenue call per order and 128 logical Merge calls. Maximum total revenue is 524,288,000 cents, within signed 32-bit range.
* [The host](Program.cs) streams canonical unquoted integer rows, checks the input domain, allocates 16 buckets per measure, counts accepted orders, sums each partition and writes nonempty buckets in key order. It does not implement general CSV quoting or arbitrary SQL. [DuckDB](reference.py) uses typed read_csv, a filter, grouped count and sum, and ORDER BY. Its CSV engine, query planning and aggregation strategy differ from the host. The SQL connection requests one thread and a 256 MB memory limit. The host uses one serial loop without a database memory cap.
* Python independently decodes CSV and folds unbounded integers. Every launch must match every line of `bucket,count,revenue_cents` byte for byte, including the discard. The check command also covers fully empty inputs, absent groups, quantity and price boundaries, invalid partitions, the maximum merge, and all 16,000 valid status, quantity and cents combinations against C# arithmetic.

## Exploratory capture

Base `8e79f30821d87d2a5a21a5753bf69c027c257e27`, Apple M4 Pro, Python 3.14.2, .NET SDK 10.0.302. Median process milliseconds across nine fresh launches after one discarded launch per cell. Seed 3529 shuffles the three engines in each block. Both managed publications are self-contained .NET 10.0.16 with one reported processor and tiering disabled. The reference includes cold Python startup and DuckDB import. Filesystem caches may be warm. The cooperative lock does not control unrelated machine load or CPU affinity.

| Case | Rows | Accepted | Groups | Revenue in cents | Python + DuckDB | Give JIT | Give Native AOT |
|---|---:|---:|---:|---:|---:|---:|---:|
| Four partitions | 65,536 | 32,762 | 16 | 73,817,157 | 93.691 | 34.432 | 11.050 |
| Fourth empty | 49,152 | 24,605 | 16 | 55,456,008 | 88.681 | 30.909 | 9.815 |
