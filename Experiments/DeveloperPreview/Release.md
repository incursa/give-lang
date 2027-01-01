# Give Developer Preview 1 verification

An outside developer should be able to start with [a greeting](../../examples/learn/Language%20101.md), [build and debug a print quote](README.md), and [share a period library between a CLI and a service](../../examples/periods/). The source, deployment and measurement contracts are in the [language reference](Language.md), [predeclared matrix](Matrix.md) and [measurement protocol](../../Benchmarks/Preview/Protocol.md). The [verification notes](../../GIVE_PROGRESS.md) connect the examples to the checks they exercise.

## Reproduce in a clean local copy

Run this from the research repository. A plain Git archive contains the committed examples, including the original greeting. It excludes ignored caches and any programs you are editing. The native check needs .NET 10, its matching runtime and Native AOT packs, a native linker, Python 3.10+, Node.js, npm, a POSIX shell and VS Code desktop. The archived stream study recommends Python 3.11 or later. Use the extension development host on a trusted local copy. No installed extension is required.

```sh
set -eu
mkdir -p tmp
release=$(mktemp -d "$PWD/tmp/give-clean.XXXXXX")
git archive -o "$release/source.tar" HEAD
mkdir "$release/source"
tar -xf "$release/source.tar" -C "$release/source"
cd "$release/source"
sh Experiments/DeveloperPreview/release.sh
```

[The release script](release.sh) first runs `sh Experiments/Architecture/check.sh`. That suite can also run alone without the platform-specific AOT packs, npm or VS Code. It includes the offline scorecard tests, the public CLI walkthrough, compiler and runtime checks, model round trips, generated and independent implementations and minimized failure cases. The release script then adds Native AOT, the saved lessons, the debugger process and adapter checks and the extension. The two Give desktop runs create disposable VS Code data and extension directories under a short, private `/tmp/give-code.*` path. A separate [language experiment](../LanguageLab/) checks the proposed syntax and navigation in a third disposable profile under `/tmp/give-lab.*`. No experiment is installed into the user profile. This keeps local socket names short even in a nested checkout. The sample app stays under the clean copy so it finds the corresponding launcher. Set `CODE` if the desktop executable is outside the usual location.

The CLI can use a populated `NUGET_PACKAGES` cache, `GIVE_RUNTIME_VERSION` and an absolute `GIVE_NUGET_SOURCE` for offline native publication. The editor build runs `npm ci` inside the clean copy. With a populated npm cache, use `npm_config_offline=true`. To check desktop and mobile scorecard behavior, make a local Playwright installation resolvable by Node, install its Chromium engine and set `GIVE_TEST_BROWSER=1` before running. The script prints a new directory with the reconstructed scorecard, its JSON data, the separately measured Dense diagnostics, the historical comparisons and the scan and copy retests. [Rerunning the private timings](../../Benchmarks/Preview/) requires the documented lab inputs.

## Evidence by outcome

| What to exercise | Where to look |
| --- | --- |
| Write applications and libraries in Give | [Scoped module cases](../LanguageChecks/ScopedModuleChecks.cs), [CLI module checks](../LanguageChecks/modules.py), [console checks](../LanguageChecks/ConsoleChecks.cs) and [shared type rules](Language.md). Moving files preserves symbol identity. The consumer cases cover private symbols, ambiguity and rejected construction. |
| Share a private helper across files | [Meter display and service](../../examples/collections/readings/README.md), [source and dependency pins](../ExpressionChecks/peer_sources.py) and [editor checks](../Editor/tests/peerHelpers.cjs) cover file order, projection, stale source, privacy and both public entries. |
| Author computations directly | [Plan and entry APIs](../Computation/ApplicationBoundaries.md), [direct authoring and link checks](../ModelChecks/), [a build without Give](../ModelLanguage/#start-without-the-give-compiler), [Python and Give round trips](../ModelLanguage/#compare-with-give), [linked service replays](../ModelLanguage/Linked.md) and [edit measurements](../ModelLanguage/Results.md). The checked compact and textual representations are experimental. The wrapping profile is a distinct contract. |
| Share code at scale | [A 100-entry application](../../Benchmarks/Preview/Project/) with immutable snapshots, concurrent calls and one private edit. Four affected entry summaries refresh, 96 others stay unchanged, no unrelated entry rebinds occur and a clean rebuild reproduces the edited bytes. |
| Run real applications | [Incursa.Time](../../examples/periods/), [calendar and fixed durations](../TypesBcl/), [paste and schedule a reminder](../../examples/reminders/README.md), [service conformance](../RequestHost/preview.py), [receipt retry and fencing](../PlatformStudy/#attempt-identity-retry-and-explicit-publication) and [a separate print queue](../../examples/print/). Hosts own I/O, admission, cancellation, resource claims and publication. |
| Update an owned value | The [receipt example](../UpdateChecks/README.md), [module checks](../ExpressionChecks/update_modules.py), [mixed callback checks](../UpdateChecks/CallbackUpdateChecks.cs) and [desktop test](../Editor/tests/updateHost.cjs) cover replacement, immutable earlier bindings and refused targets. |
| Use a checked library theorem | [Give and JavaScript proof models](../LibraryProofChecks/README.md), [runtime and constant calls](../../examples/collections/predicates/README.md), [reloaded specialization](../TranslationChecks/ordinals.py) and [VS Code](../Editor/tests/theoremHost.cjs) exercise the same declarations. The optional [pinned reference replay](../FastId/proofs.py) measures observable results and logical work separately. |
| Publish a typed table | [Inventory and Catalog](../../examples/tables/Typed.md) build checked data, then run a separate query from an approved pin. [Independent data checks](../PipelineJS/typed-source.cjs) cover structural interoperation. |
| Build user collections | [Direct lookup](../../examples/fastid/frozen/README.md), [ordered dictionary](../../examples/fastid/dictionary/README.md), [validated tariffs](../DictionaryExamples/README.md) and the [receipt examples](../CollectionContracts/README.md) compare build work, failure, bounded traversal, source and pinned imports. |
| Deploy numeric business rules | [Numeric deployment checks](../NumericHost/check.py) compare the checked runner, emitted CIL JIT, Native AOT and standalone Wasm in Node against independent interval and checked arithmetic oracles. All six numeric statuses pass through the published programs. [Counted loops](../NumericHost/#counted-loops) cover the unchanged Savings and Orders plans plus a guarded inventory update. [Portable JS checks](../PipelineJS/) exercise a wider model. Unsupported features must be diagnosed before target execution. |
| Explain a result | [Public command checks](check.py) cover creation through bundle verification, source replay, unused arms, construction failure, a wait and an ordered effect. [VS Code tests](../Editor/tests/preview.cjs) open a new project, exercise IntelliSense, navigation, diagnostics and Run, stop at a source breakpoint and step backward. |
| Preserve semantics and boundaries | [Architecture suite](../Architecture/check.sh), [assembly checks](../Architecture/), [arithmetic differentials](../PipelineChecks/NumericChecks.cs), [entry tests](../EntryChecks/) and [restart tests](../PlatformStudy/restart.py). The older profiles and their [migration guide](../LanguageChecks/Migration.md) remain available. |
| Measure work and cost | [Offline scorecards](../../Benchmarks/Preview/), [results and limitations](../../Benchmarks/Preview/Integrated.md) and [raw evidence](../../Benchmarks/Preview/release-evidence/). The timings are tied to their archived revisions. The release check verifies the current integrated tree separately. |

[Typed strings](../ModelLanguage/Text.md) keep the original Boxes wording within 35 slots. The [migration suite](../StringConstants/migration.py) independently builds a compact program, checks old ZIP bytes, mixed imports, stale pins, exact size limits and rejection of unsupported versions. [Language checks](../LanguageChecks/TextConstantChecks.cs) preserve module identity, demand and both lowering modes. The [comparison](../StringConstants/) retains the old expansion failure and both independent trial encodings for review.

## Distribution notices

Check the [package contents](../../docs/third-party.md#what-goes-in-a-package)
from the same revision as the build. Verify the [VSIX](../Editor/vsix_notices.py)
before copying it into a folder kit. Run
`python3 -IB Experiments/OfflineKit/test_notices.py` for the portable checks
and the [kit verification](../OfflineKit/README.md) on the target Mac.

## Browser compiler and playground

Check the compiler under development and the compiler bundled with the site
separately. The site's verifier checks out its recorded upstream revision.
Passing it can leave a newer compiler change untested.

1. In the language checkout, [build both browser profiles](../BrowserWasm/README.md#build-the-static-files).
   Run the [reference comparison](../BrowserWasm/README.md#compare-source-positions-checked-execution-and-cil).
   Record accepted programs, unsupported inputs and mismatched diagnostics separately.
2. Run the [worker checks](../BrowserWasm/README.md#verify) with the site's
   `src/lib/engine.ts` and the matching compiler check directory. Include
   `--outcomes` and run each profile in Chromium and WebKit. Check failures,
   retained results and the next successful edit.
3. In a separate site checkout with its test dependencies installed, run
   `npm run verify:compiler -- /path/to/give-lang --browsers`. Supply a Git
   checkout containing the recorded revision. Compare the bundled compiler,
   adapters and example images with the rebuild, then check the offline
   editor's results, refusal locations and downloaded program bytes.

Record the compiler revision and image digest for each run, the site revision
and the browser versions. A local preview exercises the packaged files.
Verification of a deployed site is a separate check.

## Reading the separate measurements

The [implementation scorecard](../../GIVE_SCORECARD.md) tracks follow-up studies separately from the original release captures. [Caller allocation](../../Benchmarks/PortableOwnership/Results.md) includes checked scalar snapshots and a character collection. [Elapsed trials](../../Benchmarks/PortableElapsed/Results.md) retain both noisy and inconclusive comparisons. The architecture check replays those records offline. Running the release does not collect new timing samples for either study.

| Release file | What to check |
| --- | --- |
| `integrated.html` and `integrated.json` | [Four release captures](../../Benchmarks/Preview/Integrated.md) compare `8c23050` with `82371e0`. The **Period & retests** view keeps the [longer stage and process probes](../../Benchmarks/Preview/release_repeat.py) and the later [checked Period comparison](../../Benchmarks/Preview/period_pair.py) through `a31816c` separate. See `release-repeat.json` and `period.json` for details. |
| `scorecard.html` and `scorecard.json` | [Original campaign](../../Benchmarks/Preview/Results.md) through `de28bc6`, the separate `9a1694f` Dense comparison and historical checks. |
| `numeric.html` and `numeric-comparison.html` | [Five original numeric problems](../../Benchmarks/MatchedView/) at `82371e0` and [fresh paired measurements](../../Benchmarks/MatchedDelta/) including the `c85a7bc` proofs and `b43f9c7` combined compiler. The native [caller controls](../../Benchmarks/Matched/Findings.md) replay in `numeric-bridge.json`. |
| `numeric-current.json` | [Rebuild six kernels](artifacts.py) from the current sources and inspect the actual deployment metadata. An empty `differences` array means the current plan and code hashes, ABI and available proof counts agree with the measured program. A changed compiler needs its own timings. |
| `conditional.txt` and `lowerings.json` | [Wrapping CIL](../../Benchmarks/CilLimits/Results.md) from `82371e0` to `324ab82` and an [independent audit](../../Benchmarks/LoweringAudit/) of the checkout under test. |
| `streams/comparison.json`, `quotes/comparison.json` and `async-shape.json` | [Streaming and early exit](../../Benchmarks/MatchedNext/) plus a [completed-task quote service](../../Benchmarks/MatchedNext/Service/) over the same two wrapping compiler revisions. The quote result measures local dispatch and allocation. The calendar service in the scorecard includes admission, transport and waiting. |

A fresh release run executes the current compiler, applications, editor and deployment tests. It verifies and replays archived measurements offline. It never substitutes old timing samples for current execution. On the archived `324ab82` build, the local quote service took 20–31× as long as its handwritten control with completed providers. That build creates per-request state and demand cells. It predates [the sequential async path](../Library/Cil.md#exports-with-clr-reads-and-ordered-effects) at `0feab4a`. There is no preview timing claim for the later path. The [follow-up controls](../../Benchmarks/MatchedNext/Service/#recommended-controls) separate that cost from suspension, cancellation and publication.

## Deployment boundary

For a project-by-project view, run the [optional inventory](../NumericHost/#check-the-repository-projects). It records the supported targets, reasons for exclusions and checked results independently of the saved performance campaigns.

The production numeric subset has a fixed-width scalar result and flattened numeric inputs. The print queue uses the existing pipeline targets. The retained service and ordered console use host-linked entry plans. Neither supplies a general HTTP server or a native compilation path for arbitrary hooks. Publication guarantees depend on the selected host. The local receipt demonstration exercises process restart and contention on a supported filesystem. It does not establish power-loss durability or distributed consensus. The editor supports package binding over selected open files and scalar replay. Full project-wide refactoring, native source debugging and full LLVM coverage remain outside this preview.
