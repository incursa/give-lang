# Read-only fclones reference

This runs Piotr Kołaczkowski and contributors’ [fclones v0.35.0](https://github.com/pkolaczk/fclones/releases/tag/v0.35.0), commit [a74f90d293e05856d19a4c0ac2b29b46ef16cf23](https://github.com/pkolaczk/fclones/tree/a74f90d293e05856d19a4c0ac2b29b46ef16cf23), [MIT, copyright 2020 Piotr Kołaczkowski](https://github.com/pkolaczk/fclones/blob/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/LICENSE). No upstream code, generated data or binaries are vendored. Preserve the downloaded LICENSE and review the separate dependency licenses before redistributing any artifacts. The generator, oracle, timing driver and runners here are local benchmark code.

## Run from the repository root

Use Python 3.10+, tar, Rust with Cargo (tested with 1.90.0), a C toolchain and linker on macOS or Linux. The first build needs network access to GitHub and crates.io. Use a clean build environment with no custom Cargo profile or target overrides.

```sh
d=Benchmarks/FclonesReference
python3 -B "$d/build.py"
python3 -B "$d/run.py" --repeat 1
python3 -B "$d/test_reference.py"
python3 -B "$d/run.py" --scale all --repeat 5
```

The first run is a small smoke check. Each benchmark prints its JSON path under `tmp/fclones-reference/run-*/`. Each run creates fresh generated trees and retains them for inspection. Budget about 183 MB of logical file contents per full run plus filesystem overhead, downloads and build products. Only the read-only `group` path is invoked. No input directory argument is accepted by the runner.

`build.py` verifies the codeload archive SHA-256 before extraction, uses the committed Cargo.lock, default features and upstream release profile (LTO, panic abort), and limits builds to two jobs. It builds the original CLI first, then adds the local timing driver as a second binary target in the scratch source tree. The build rejects a changed upstream archive. The JSON records the revision, compiler, archive, lock, binaries and local source digests. Rustup users can scope a previously installed toolchain to the build via `RUSTUP_TOOLCHAIN=1.90.0`.

## Measurement boundaries

| Variant | What is timed | Hash |
| --- | --- | --- |
| A-sha256 | First upstream `group_files` call per fresh process, from storage discovery through final sorting | SHA-256 |
| B-sha256 | Unmodified CLI from process launch through JSON output and exit | SHA-256 |
| B-metro | Same full CLI with upstream default hash | MetroHash128 |

A is for matching the staged discovery algorithm. It includes filesystem I/O, storage detection, lazy device pools and normal diagnostic logging. The global Rayon pool is created before timing. Argument parsing, report rendering and exit are outside A. A comparator must match actual stage work and disclose hash provider, buffering, ordering, metadata and scheduling differences before attributing any delta to a language. In particular, the upstream lock pins RustCrypto sha2 0.10.8 without the asm feature. On aarch64 this selects the [software compression implementation](https://docs.rs/crate/sha2/0.10.8/source/src/sha256.rs). A different platform cryptography provider can change CPU cost even for identical SHA-256 digests and bytes. B includes output to a temporary file via stdout. Shell-equivalent B invocation for width 2, with the last flag pair omitted for Metro, is

```sh
tmp/fclones-reference/target/release/fclones group --format json --no-ignore --min 1 \
  --max-prefix-size 4096 --max-suffix-size 4096 --threads default:2,2 --threads main:2 \
  --hash-fn sha256 -- "$generated_root"
```

One checked warmup per variant and width precedes alternating forward/reverse sample order. Generation and the full-byte oracle warm the filesystem. No page-cache flushing, CPU pinning or fclones hash cache. The median throughput numerator includes all regular input paths. Each sample retains process wall time, output byte counts, user and system CPU seconds and peak RSS from wait4. CPU and RSS always cover the **whole child**, including reporting for A. The extra A wall timer is Rust Instant. Warmups do not warm a persistent process. Results under uncontrolled contention are exploratory.

All traversal, filtering, scheduling, hashing, grouping and reporting are upstream Rust and its dependencies. Python launches one child at a time, builds fixtures, checks results and records evidence. The local Rust driver sets pool widths, calls the library and times it. A separate width-1 diagnostic run counts upstream progress events and records cumulative timestamps at upstream info logs. It is excluded from samples. There is no MonadSharp source, plan, automatic compiler parallelism, BCL, CIL or runtime work here.

## Inputs and checks

Each block has 60 paths including two empty files, one unique length, tiny and same-size unique files, a shared group spanning folders, pairs at 1, 4095, 4096, 4097, 65535, 65536 and 65537 bytes, and five 128 KiB files with controlled head, body and tail differences. Data is deterministic SHAKE-256 expansion plus fixed bytes for the one-byte pairs. No links occur in timed data.

| Scale | Blocks | Paths | Bytes | Duplicate groups | Reported paths |
| --- | ---: | ---: | ---: | ---: | ---: |
| small | 1 | 60 | 1,131,354 | 9 | 18 |
| mixed | 32 | 1,920 | 36,203,824 | 257 | 576 |
| medium | 128 | 7,680 | 144,821,440 | 1,025 | 2,304 |

The independent oracle groups complete byte strings. It verifies exact path membership, lengths, SHA-256 where selected, version and every report statistic on every invocation. Metro digests are checked for shape and consistency across runs. They have no independent Metro implementation here. Errors, warnings and stage-count drift fail the run. The manifest is checked again afterwards. Input and group checksums use SHA-256 over compact JSON with no trailing newline. The manifest includes relative slash paths, lengths and lowercase SHA-256 hex for every file, sorted by path. Group identities are sorted arrays of sorted relative paths. Timestamps, command lines, root paths and upstream report ordering are excluded from equivalence.

The separate test pass covers hard links alone and with a distinct copy, symlinks, hidden paths, empty files, a size cap, inclusive rehash boundaries, swapped ends and corrupted oracle inputs. The fixtures assume ordinary POSIX paths and link support. Windows, concurrent mutation, non-UTF-8 filenames and mixed devices remain outside this measurement.

## Pinned source behavior

See the [pinned Rust modules](https://github.com/pkolaczk/fclones/tree/a74f90d293e05856d19a4c0ac2b29b46ef16cf23/fclones/src).

1. `walk.rs`, `config.rs`, `file.rs` and `group.rs::scan_files` use a Rayon scope, spawn directory-entry visits and gather file metadata into thread-local vectors. Depth is unlimited by default. Dot names and symlinks are skipped. The default ignore stack uses global rules and directory .gitignore or .fdignore. We disable that stack for repeatability. The default inclusive minimum is 1 byte and there is no maximum. The scanned counter includes directory entries before filtering.
2. `group.rs::group_by_size` uses a BTreeMap. Default duplicate selection requires more than one identity. Unix uses device and inode, Windows a volume and file ID. Repeated paths are pruned by location and path hash. Hard links count as one replica by default, but every alias can appear if another independent copy qualifies. In the ordinary single-root case the reported redundant count is paths minus one per qualifying group. Thus log “candidates” are redundant counts, **not the number of hashes**.
3. `device.rs` uses sysinfo devices and mount prefixes, including macOS APFS Data remapping. The initial location key has a device index and low inode bits. Linux attempts physical extents for non-SSD media. SSD maximum prefix and suffix default to 4 KiB, HDD and unknown to 16 KiB. For files longer than the prefix cap, the actual prefix read is the device minimum of 4 KiB. The matched runs explicitly cap both ends at 4096. Suffix threshold is the maximum across participating survivors, 64 KiB on SSD and 64 MiB on HDD or unknown. Thread flags cannot change this threshold.
4. `group.rs::rehash` partitions qualifying groups by device and sorts by location. Adjacent identical IDs share a hash task. Results stream over a channel into one grouping map keyed by length and digest. Each stage drains before the next. Suffix hashes are XORed with prefix hashes, so reversed ends can merge across prefix groups. Full hashing rereads surviving groups with multiple IDs at or above the prefix cap, **including exactly 4096 bytes**. Shorter files already fit within the prefix. The final decision uses hashes without a byte comparison. `hasher.rs` reuses 64 KiB thread-local buffers. The selected SHA-256 retains all 32 bytes.
5. `main.rs`, `device.rs`, `group.rs` and `rlimit.rs` use a global Rayon pool plus lazy random and sequential pools per device. SSD defaults to four times logical CPUs for both, HDD to one for each, unknown to four times CPUs for random and one for sequential. The runner sets main and both device widths to 1 or 2. A width is **per pool**, never a process-wide thread cap. Scoped producer threads feed FIFO work with eight outstanding permits per device worker and an additional open-file semaphore on Unix. Prefix and suffix use random pools and full hashes use sequential pools.
6. `group_files` sorts descending by length then the little-endian first 128 digest bits and sorts paths within groups. `write_report` and `report.rs` serialize a header with statistics and JSON groups with length, digest and paths.

## What the reference can establish

`probe` captures prefix and suffix hash attempts and completed full-hash bytes. `model` derives expected work from the fixture layout and observed device policy, including full hash count, skipped full reads and logical bytes hashed. Logical bytes can include multiple reads of one file. They do not measure device traffic. There are no direct measurements of task creation, stealing, cancellations, queue waits, managed allocations, physical disk bytes or critical path.

A competitor needs file identity distinct from path identity, bounded range reads, borrowed reusable buffers, incremental hashes and a separate per-device capacity policy. Independent groups could advance sooner than the global barriers, but global regrouping, alias handling and storage locality need explicit checks. Compare counts and stage times before attributing improvement to scheduling. A branch skipped by a filter is different from a canceled task.

## Exploratory observations

Two runs on one Apple M4 Pro (14 logical CPUs, 48 GiB, APFS detected as SSD), macOS arm64, Rust 1.90.0, Python 3.14.2. The table shows the second run’s median wall time in milliseconds from five measured fresh processes per cell. Within each cell the left value uses width 1 and the right uses width 2.

| Generated input | A SHA-256 | B SHA-256 | B MetroHash128 |
| --- | ---: | ---: | ---: |
| small | 30.91 / 30.26 | 36.92 / 35.78 | 34.73 / 35.04 |
| mixed | 130.81 / 92.72 | 139.22 / 98.44 | 84.44 / 69.72 |
| medium | 444.16 / 292.22 | 460.23 / 288.59 | 236.82 / 183.89 |

The first run’s medium B Metro medians were 336.20 / 253.64 ms. The CLI binary digest was identical across passes. This large variation makes cross-run rankings unreliable. Even A and B are different process samples, so subtracting these medians cannot isolate reporting time.

In the second diagnostic pass, initialization before scanning took 28.9 ms of the small discovery’s 32.9 ms. On medium, the intervals from path pruning to prefix completion and from suffix to full-hash completion took about 180 and 216 ms respectively. These include scheduling and regrouping. The probe counted 7,296 prefix attempts, 1,024 suffix attempts and 102,760,704 full-hash bytes. The fixture model implies 1,664 full reads among 7,424 selected files and 120,324,352 total logical hash bytes. All 1,025 reported groups and 2,304 paths matched the independent oracle.

The second pass checked all six settings on all three scales, including warmups, after adding a regression for diagnostic JSON interfering with log parsing. The five integration tests also passed. In the 64 KiB swapped-end case all four files reached the suffix pass. Two shared the XOR value and consumed 131,072 full-read bytes together. No false duplicate was reported.
