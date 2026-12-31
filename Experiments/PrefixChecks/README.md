# Redistributing prefix work

Run `sh Experiments/PrefixChecks/run.sh` from the repository root with the .NET 10 SDK. The script uses a local restore source and two build jobs. It writes build files under `tmp/prefix-checks` and prints a JSON trace for the successful two-lane handoff.

Use `using var policy = PrefixExecution.Redistribute();` around a prefix invocation to enable redistribution. The default still maps the fixed frontier. The root builds that frontier in both modes. A visitor tests `state.Offer(buffer, placed)` before local descent. True transfers the subtree to the team. False requires immediate local traversal. The returned frontier count always refers to the original split.

The caller and helpers share the current CPU budget. Nested runs and one-lane runs stay local. A donation copies the buffer only when there is credit for another outstanding task. The count includes running and queued tasks. Fixed prefixes are claimed first. The runtime accepts donated prefixes at most two levels below the split and at most 65,536 donations per invocation. These limits control scheduling only. They cannot skip candidates. Deep skew may remain serial.

An admitted non-root job in a parallel traversal copies its buffer on the consuming worker before descent. This keeps workers from repeatedly modifying neighboring arrays produced together. Each copy contains at most 32 bytes of payload. The copy is per admitted subtree, including donations. A single lane can work directly on the original snapshot.

The trace uses ordinal zero for the root, positive ordinals for fixed prefixes, then increasing IDs for donations. Offset names the parent, with -1 for the root. Length gives prefix depth, Bytes the full buffer size, and Count the task's own candidates. Completion order and the distribution of work can vary.

The synthetic visitor checks all four counts and the original frontier size for 168 combinations of alphabet size, depth and split. A separate gate starts from one fixed prefix and forces a parent and child to rendezvous. It checks buffer isolation, depth rejection, two active threads, fault selection, cancellation drain and scope restoration. The timeouts detect stalls. This checks the runtime API directly. Compiled visitor correctness and performance need their own evidence.
