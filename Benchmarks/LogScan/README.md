# Classify HTTP status logs

From the repository root with .NET 10 and Python 3, run

```sh
sh Benchmarks/LogScan/run.sh --check
printf '200 ok\n404 missing\n503 overloaded\n' > tmp/status.log
sh Benchmarks/LogScan/run.sh tmp/status.log --trace
```

Each record starts with a three-digit status 100–599, optionally followed by a
space and an opaque message. Use LF or CRLF. The final newline is optional.
The driver reports counts below 400, 400–499 and 500–599. A bad record
stops the invocation without a partial report.

[LogScan.gv](LogScan.gv) defines the decoder, classification and
histogram. The build exports a [pipeline](../../Experiments/PipelineChecks/)
and compiles it to RecordPipeline.dll. The generated loop pulls records, calls
the classifier and reduces to three counts without materializing collection
arrays. C# opens the input, binds the [BCL operations](../../Experiments/RecordBcl/),
requests a runtime reduction and formats the report. The compiler and plan
reader are build dependencies only.

The default path reads bounded waves of up to four 1 MiB blocks. Each line,
including LF if present, must fit one block. The [runtime](../../Experiments/RecordRunner/)
limits total input to 4 GiB, computes private histograms and adds them in
order. The optional `--trace` path retains one stable snapshot up to 32 MiB
to give the [traversal viewer](../../Experiments/PlanViewer/README.md#traversal-timelines)
a single byte origin. That diagnostic path schedules range indexing with four
workers and a 1 MiB index budget. It can accept longer lines within the snapshot.

The [compatibility test](../../Experiments/RecordChecks/check.py) requires
byte-identical plans from the new source and [Status.msf](Status.msf)
with [records.json](records.json). The local check compares both execution
paths with Python on generated logs through 150,000 records and seven
malformed inputs. It separately exercises 33 MiB plus a final unterminated
record and rejects a line one byte over the limit.

## Compare to the previous batch driver

Supply a trusted, separate checkout of commit `272e254`. Run
`python3 Benchmarks/LogScan/compare.py PATH_TO_OLD_CHECKOUT > tmp/logscan.json`
after creating `tmp`. Each generated workload runs once per engine to warm
the filesystem, then eight times per engine in alternating order. The
process timer includes startup, JIT, file I/O, indexing and reporting.
Child CPU time includes every thread. Four logical processors are requested.
Every process must return the exact expected counts. These runs compare
complete deployments, including the old JSON loader and both host versions.
