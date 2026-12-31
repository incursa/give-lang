# Two-worker cooperative stream adversary

From the repository root with .NET 10, run

```sh
sh Benchmarks/CooperativeAdversary/run.sh
```

The script builds with two MSBuild jobs, an empty local package feed and
artifacts under `tmp/cooperative-adversary`. One JSON record on stdout
describes 16 public runtime checks. Any failed assertion or stalled gate
fails the process. All items are generated one-byte arrays.

## How the test forces overlap

The test sets `Rolling` and `Cooperative`, disables adaptive filtering,
and uses three slots and two workers. The shared policy allows a single
helper. The following gates exercise the current FIFO policy, which gives
ready ordered work and new admissions priority over the caller taking a
kernel. Ordinals start at zero.

1. The second source pull waits until the helper starts projection 0.
   That projection waits for the caller to start projection 1 after the
   ring fills. The caller then waits for the helper to start projection 2.
2. The helper holds projection 2. The coordinator decides items 0 and 1
   in order and takes transform 0. This releases projection 2. Transform 0
   waits until the helper enters transform 1.
3. With transform 1 held, the caller can commit 0, issue its receipt,
   release its input and run replacement projection 3. Items 2 and 3
   forward projections and must skip their transforms. The successful run
   checks exactly three caller kernels and three helper kernels.
4. A sibling stream under the same policy checks permit exhaustion while
   the helper is held. A second sibling checks permit return after drain.

Each borrowed and pooled run covers success, caller transform failure,
commit failure, cancellation during a successful commit, receipt failure,
replacement projection failure, held transform failure and cancellation
after refill. The checks cover the visible prefix, fault identity or token,
source disposal, live buffer contents, helper exit before scope return,
and disposal of transferred inputs. Receipt counts include an observer
invocation that throws. A successful commit that cancels still gets its receipt.

The 12-second watchdog bounds stalls. Gates determine ordering. These
witnesses are specific to this cooperative FIFO implementation. A different
queue policy would need a fresh gate arrangement. They do not establish
fairness, general race freedom, throughput, or compiler and backend behavior.
