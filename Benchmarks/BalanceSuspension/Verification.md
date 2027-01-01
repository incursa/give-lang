# Slot 30 independent runtime checks

Both deployed builds passed the same CLR behavior checks before measurement. The deployment team separately replayed the [cold cases](Admission.md) on JIT and Native AOT. The release tests below exercise the actual generated assemblies and the exact runtime inputs to each native build. They do not prove correctness for every possible schedule.

## What was held constant

The service source, the two callback sites, the generated service, the caller IL and the independent-read strategy matched. Only the runtime changed in the paired JIT directories. The no-trace read path carries less metadata across suspension. It retains two asynchronous scopes between the provider and its caller. The trace path keeps its original metadata. Claim, capture, join, aggregation and the public ABI stay in place.

For each revision the independent runner compared the runtime and MatchedFlows bytes loaded by the checks with both the JIT deployment and the corresponding AOT linker inputs. The [admission hashes](Admission.md) cover the service, caller, runtimes and native images. The independent runner verified all 288 positions in the schedule. Each pair of successive blocks uses opposite orders, and each arm of each revision appears twice in each position per case and engine.

| Frozen evidence | SHA-256 |
|---|---|
| Deployment manifest | `27484e6c3d544fbaf3dc57c7d997290067644abe1b7b2dd5b61ab884b923bac0` |
| Independent check receipt | `920f5c3d160dd95ddf3c484f008fbe8345e4bbec0af9f0723b94ae76300809f0` |
| Inspected flow plan | `5c514f028987861a238c6f52b06a614de2c61503dee044488438d91296091e8e` |
| Independent.dll | `0d425ce77db0f6cc3347f6dc285a7333f1c16bf55bf98f5f9de55aff58143565` |
| 184 Dual rows | `d25eb69b3494c1c0a7d1b9d657defe0d599a66022ff518c1829e667e13b74eb4` |
| 80 Quote rows | `f37972b14b9c3bdf861b5b2a4fbc1fe93121c990d304f572d980f2da3d8c44c9` |
| Additional 1,728 CLR context and settlement rows | `e2f9b092e250a8d369c3eadc766cb3d29cf2d9067f9e4f2c7148eb841fb51773` |

## Behavior checked

The [Dual cases](../../Experiments/ServiceParity/Dual/Program.cs) compare pending reads, simultaneous releases, duplicate errors, task status and slot-ordered exception identity. They exercise synchronous failures, null tasks, pre-cancellation, cancellation between admissions, late failure, matching cancellation and foreign cancellation. The lifetime and transfer cases check observer and context behavior. The extra independent probe covered displaced observers, suppressed context, foreign releases and chains of up to eleven context changes. Only racing sibling notifications were normalized, after checking admission and phase order.

The [suspended cases](../../Experiments/AsyncChecks/SuspendedIndependentChecks.cs) cover reverse release, each single-pending side, both pending, failure order and cancellation with an outstanding sibling. The [shared task cases](../../Experiments/AsyncChecks/SharedProviderChecks.cs) make both providers return one pending task and invoke Balance again inside the first callback. They check synchronous and queued continuations, nested trace scopes, late cancellation and duplicate failure identity in both trace modes. Both exact runtime builds passed 35 compiled async checks including these cases.

Run `sh Experiments/AsyncChecks/run.sh` in a built checkout to exercise the current async checks. The two original deployments and the additional probe are historical lab evidence. A rebuild of the current checkout alone cannot recreate the paired trial.
