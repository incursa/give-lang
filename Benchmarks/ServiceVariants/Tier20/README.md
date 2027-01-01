# Slot 20 · target-dependent provider route

[Protocol](../Protocol.md) · [Original driver preparation](../README.md) · [JIT diagnostic](jit.txt) · [Native AOT diagnostic](aot.txt)

The ordinary caller and all matched controls stay unchanged. The unobserved emitter uses the same three unary provider sites for both targets. The runtime chooses by RuntimeFeature.IsDynamicCodeCompiled. The provider's identity and whether its work will finish synchronously are unknown at that decision. AsyncLocal, execution context and synchronization context isolation are CLR interoperability concerns.

## Image verification

Use b100aebbecf4087dd3efb3c330590678d808e6d5 plus seq on both sides. Add only trace07, guard11 and tier20 to the candidate, in that order. The compiler owner provides the patches separately. In the original preflight command set the variant to tier20 and repeat --patch for those three. Keep the same external artifacts path convention on both sides.

| Input | SHA-256 |
| --- | --- |
| seq.patch | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 |
| trace07.patch | 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 |
| guard11.patch | d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d |
| tier20.patch | a7bf3da31ae478c184e121bbfd7bbaae21cb7c99b410e50856e77c8abba2d1aa |
| Quoting.dll | f4fce8bf75dc9ed4f6b1b6b9ecdbf1411f52b358e39aa53784c2218f072b3bad |
| Monad.Runtime.dll | 8e3b27ebe274399f96e7102150352ac133ebcae3fe2aa4adfe1121332ac0c294 |
| Attribution.dll (JIT) | d7a3ba5e7eba70bf9f2f0f743b13d5b899eed2eb57f57d1353cd0871f086b295 |
| Attribution (Native AOT) | e070ab31a7f828c864dce656e755b470f8d62978981cc1351aedcbc739d8a818 |
| Preflight manifest | 17a51b5a54f80e2c5082ea1d018a55884a4cc896d93feb0d8b48d0b48ad517ff |

A fresh second extraction produced the same runtime hash with --artifacts-path. The default project-local layout changed the embedded PDB path and produced a different hash. Only the external build is admitted. The exported Quote assembly is byte-identical to Slots 12 and 13. The verified plan, 348 controls, 36 complete oracle traces, 80 callback records per build and four lifetime settings matched. The original context tests, 8,192 quote probes, reentry and binary failure and cancellation controls passed.

## Untimed checks on the actual drivers

The [JIT method list](jit-methods.txt) comes from the real held-lookup correctness invocation with a diagnostic switch. The listing includes the generated AdvanceUntraced, ProviderActivation with the unary type argument, and the settlement path. The [Native AOT call sites](aot-calls.txt) come from the actual driver and its symbol file. The three direct branches inside Quote.AdvanceUntraced all call AwaitOneUntraced. Addresses are specific to the pinned arm64 image. These are code path checks. No elapsed times are collected in these commands.

~~~sh
driver="$OUT/variants/attribution"
DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0 \
  DOTNET_JitDisasm='*AdvanceUntraced* *InvokeOneUntraced* *Activation*:*' \
  DOTNET_JitStdOutFile="$DEST/jit.asm" "$driver/jit/Attribution" check give \
  "$OUT/extra/Flows-directory-cached.bin" quote-held >"$DEST/checked.txt"
grep '^; Assembly listing' "$DEST/jit.asm"
bin="$driver/aot/Attribution"
nm -an "$bin.dSYM/Contents/Resources/DWARF/Attribution" | grep -E 'Sequence__AdvanceUntraced$|Sequence__AwaitOneUntraced$'
otool -v -s __TEXT __managedcode "$bin" | awk '/^00000001000653d0/ {on=1} /^0000000100065750/ {exit} on && /bl.*64090/'
~~~

## Separate context probe

The original ContextBoundaryChecks uses AsyncSequence.Run, which enters RunTraced even in the absence of an observer. Run those unchanged checks first. The [adapter](stage.py) retains their assertions and adds the untraced interface to the two private states. It chooses the same entry as the emitter based on the observation at export entry. The separate caller records synchronous stacks inside the real Quote providers and a binary probe. It checks that the typed results are correct, then runs the context suite with both dispatch paths. These diagnostic binaries never enter the timing schedule.

Use the same source extraction and OUT directory as the candidate build, and a new absolute PROBE directory. Use the first command alone to validate the archived stack observations without a compiler. The second builds and checks independent diagnostic executables.

~~~sh
dir=Benchmarks/ServiceVariants/Tier20
python3 -B "$dir/validate.py" "$dir"
sh "$dir/run.sh" "$OUT" "$SOURCE/Experiments/ContextBoundaryChecks/Program.cs" "$PROBE"
~~~

Both targets passed 50 untraced and 42 traced invocations, including nested calls, suppression, restoration after failure, foreign settlement and cancellation. All four recorded callbacks used provider activation on JIT. Native AOT used the async unary helper three times and the async binary helper once. Stack text depends on the toolchain. The measured Quote service is unary only. This check does not estimate the overhead of a given helper.
