# Integrated provider preflight and comparison

Use the [closed-read protocol](../ServiceClosed/Protocol.md) unchanged, including the six signatures, acceptance gates, clock boundaries, order, paired analysis and flagging criteria. The only experimental change is the candidate stack pinned in [core.py](core.py). Compare within this schedule only. The archived [Slot 16 bundle](../ServiceClosed/slot16.json.gz) supplies a check on driver sources, reference image hashes and expected events. Its timings are excluded.

The covered case is Quote slot 3 on revision a989ea8be2d53627a4ac3f937565207552820cebf2a20a5cad1bee38659ded57, with Rate(x) = unchecked(x * 3 + 1). Per 2,048 requests each arm authorizes 2,048 times. Denial skips every rate and publication. Ready and held admit all 2,048 and require 2,048 publications. Only held requires 2,048 pending authorizations and releases. Count dynamic reads separately during preflight. Pure arithmetic has no observation hook, so report potential evaluations and verify demand by replies and events. Real suspension occurs before the arithmetic. No measured cache, network, delayed lookup, context-transfer stress or historical mixed-demand case is implied.

The primary pair is bound vs open in the same DLL. Also include seq, direct C#, isolated closed C# and isolated dynamic C#. Schedule 12 blocks × 3 modes × 2 deployments × 6 arms = 432 fresh processes, one at a time. Keep each block, including reversals and adverse outcomes. Analyze time, CPU and allocation separately. Context isolation concerns CLR interoperation. There is no cross-run estimate of what any individual change saved.

## Retained code

The [inspection](retained.txt) enumerates method tokens, including delegate construction, and counts decoded CIL instructions on the JIT input. Branch counts include switch. The open frame carries three callbacks and both sequence interfaces. Its untraced body has 106 instructions and three dynamic invocation, completion and resume sites. The private bound frame carries two callbacks and only the untraced interface. Its 91 instructions include two such sites, inline multiply and add, cancellation, division and final addition. Both null guards and RunUntraced remain at the private entry. The outer bound entry checks cancelability and observation, retaining the delegate fallback to ordinary Quote. These are static counts before native compilation.

## Reproduction

Use b100aebbecf4087dd3efb3c330590678d808e6d5 plus the prior lab harnesses. Follow [the isolated offline build](../ServiceClosed/README.md) through build.sh, with a new CASE containing the seven patches in core.py order applied to its source extraction. Require the provider checks including rebind, stale revision, pending cleanup and guarded failures to pass. Preserve the newly built original separately and reuse both original self-contained drivers from the prior preflight to avoid path-dependent build variation. Set SLOT16_OUT to that prior output directory. The verifier requires its exact non-PDB deployment hashes, including Native AOT. Reproduction of the captured replay is independent of these private build inputs.

~~~sh
dir=Benchmarks/ServiceCore
mv "$out/original" "$out/rebuilt-original"
cp -R "$SLOT16_OUT/original" "$out/original"
dotnet build "$dir/Inspection" -c Release -m:2 -nr:false --source "$out/feed" \
  -p:UseSharedCompilation=false -p:NuGetAudit=false --artifacts-path "$out/il"
dotnet "$out/il/bin/Read/release/Read.dll" "$out/companion/jit" >"$out/retained.txt"
cmp "$dir/retained.txt" "$out/retained.txt"
python3 -B "$dir/core.py" --work "$out" --pins "$CASE/pins.json"
~~~

Only under a dedicated timing reservation, use the measured command from the prior protocol with core.py substituted for campaign.py and the new manifest hash and fresh destination. The same substitution applies to offline replay.
