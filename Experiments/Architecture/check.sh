#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Run offline from a checkout with .NET 10, Python 3.10+ and Node.
set -eu
cd "$(dirname "$0")/../.."

case $# in
    0) selected=all ;;
    1) selected=$1 ;;
    *) echo 'Usage: sh Experiments/Architecture/check.sh [--list|SUITE]' >&2; exit 2 ;;
esac

# The release script and the CI matrix use the same ordered suite list.
set -- evidence language libraries runtime numeric pipelines semantics collections contracts services packages
if [ "$selected" = --list ]; then
    python3 -IB -c 'import json, sys; print(json.dumps(sys.argv[1:]))' "$@"
    exit 0
fi
mkdir -p tmp

build_tools() {
    for project do
        dotnet build "Experiments/$project" -c Release -m:2 -nr:false -v:q
    done
}

check_evidence() {
    python3 -B Experiments/NumericHost/projects.py --check-manifests
    python3 -B Experiments/Architecture/check.py
    python3 -B Benchmarks/Survey/test_series.py
    python3 -B Benchmarks/History/test_history.py
    python3 -B Benchmarks/Scorecard/test_scorecard.py
    python3 -B Benchmarks/Preview/test_report.py
    python3 -B Benchmarks/Matched/test_matched.py
    python3 -B Benchmarks/MatchedView/test_build.py
    python3 -B Benchmarks/MatchedDelta/test_paired.py
    python3 -B Benchmarks/MatchedNext/test_report.py
    python3 -B Benchmarks/MatchedNext/Service/test_results.py
    # Replay recorded measurements only. New timings need the exclusive lab slot.
    python3 -B Benchmarks/ServiceFollowup/test_pair.py
    python3 -B Benchmarks/ServiceFollowup/replay.py
    python3 -B Benchmarks/ServiceFollowup/slot02.py
    python3 -B Benchmarks/ServiceFollowup/slot03.py
    python3 -B Benchmarks/ServiceLatency/test_study.py
    python3 -B Benchmarks/ServiceLatency/slot04.py >tmp/service04.md
    cmp tmp/service04.md Benchmarks/ServiceLatency/Slot04.md
    python3 -B Benchmarks/ServiceLatency/Layout/verify.py
    python3 -B Benchmarks/ServiceAttribution/test_contrast.py
    python3 -B Benchmarks/ServiceAttribution/slot05.py >tmp/service05.md
    cmp tmp/service05.md Benchmarks/ServiceAttribution/Slot05.md
    python3 -B Benchmarks/ServiceLatency/slot06.py >tmp/service06.md
    cmp tmp/service06.md Benchmarks/ServiceLatency/Slot06.md
    sh Benchmarks/ServiceVariants/check.sh
    python3 -B Benchmarks/ServiceSources/prepare.py
    python3 -B Benchmarks/ServiceDirectory/test_directory.py
    python3 -B Benchmarks/ServiceDirectory/slot18.py >tmp/service18.md
    cmp tmp/service18.md Benchmarks/ServiceDirectory/Slot18.md
    python3 -B Benchmarks/ServiceBalance/slot19.py >tmp/service19.md
    cmp tmp/service19.md Benchmarks/ServiceBalance/Slot19.md
    python3 -B Benchmarks/ServiceBalance/test_campaign.py
    python3 -B Benchmarks/ServiceBalance/slot11.py >tmp/service11.md
    cmp tmp/service11.md Benchmarks/ServiceBalance/Slot11.md
    python3 -B Benchmarks/ServiceBalance/slot15.py >tmp/service15.md
    cmp tmp/service15.md Benchmarks/ServiceBalance/Slot15.md
    python3 -B Benchmarks/ServiceClosed/test_closed.py
    python3 -B Benchmarks/ServiceClosed/slot16.py >tmp/service16.md
    cmp tmp/service16.md Benchmarks/ServiceClosed/Slot16.md
    python3 -B Benchmarks/ServiceCore/slot21.py >tmp/service21.md
    cmp tmp/service21.md Benchmarks/ServiceCore/Slot21.md
    python3 -B Benchmarks/ServiceJoin/slot22.py >tmp/service22.md
    cmp tmp/service22.md Benchmarks/ServiceJoin/Slot22.md
    python3 -B Benchmarks/ServiceIntegrated/test_integrated.py
    python3 -B Benchmarks/ServiceLoad/test_oracle.py
    python3 -B Benchmarks/ServiceIntegrated/slot23.py >tmp/service23.md
    cmp tmp/service23.md Benchmarks/ServiceIntegrated/Slot23.md
    python3 -B Benchmarks/ServiceLoad/Slot24/slot24.py >tmp/service24.md
    cmp tmp/service24.md Benchmarks/ServiceLoad/Slot24/Slot24.md
    python3 -B Benchmarks/ServiceJoinRun/report.py >tmp/service25.md
    cmp tmp/service25.md Benchmarks/ServiceJoinRun/Slot25.md
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/CalendarFollowup/replay.py >tmp/calendar29.json
    cmp tmp/calendar29.json Benchmarks/CalendarFollowup/slot29-summary.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/cold30.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/test_cold30.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/replay30.py >tmp/summary30.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/report30.py >tmp/Slot30.md
    cmp tmp/Slot30.md Benchmarks/BalanceSuspension/Slot30.md
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_plan33.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_stage33.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_replay33.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/report33.py --json >tmp/summary33.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/report33.py >tmp/Slot33.md
    cmp tmp/Slot33.md Benchmarks/OperandSuspension/Slot33.md
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/test_portfolio.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/report34.py --json >tmp/summary34.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/report34.py >tmp/Slot34.md
    cmp tmp/Slot34.md Benchmarks/NativePortfolio/Slot34.md
    python3 -B Benchmarks/SmallQuotients/test_review.py
    python3 -B Benchmarks/CalendarMembership/test_membership.py
    python3 -B Benchmarks/CalendarMembership/replay32.py >tmp/summary32.json
    python3 -B Benchmarks/SmallQuotients/review.py Benchmarks/SmallQuotients/slot31.json.gz 7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129 e7e6f0691ad2640ef9b3bc9c85e5a213a8d7a2f95939c16111e14b2117ee64e3 --sha256 10ea4bfe01fd9e08b534e36b0cc5b438e501d9c419f0b00a758df950c9cc3f52 >tmp/summary31.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/test_replay30.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableTransfer/audit.py replay Benchmarks/PortableTransfer/slot26.json.gz 3170792f9a2a97a3f825ec8654471e534610c96a87970f7640a7efe7d6380833 >tmp/transfer26.json
    test "$(python3 -B -c 'import hashlib;print(hashlib.sha256(open("tmp/transfer26.json","rb").read()).hexdigest())')" = 7f3fc1ddf450d178b9400d5d5a1c93ab1779a1b499f9e82f1d585566eb34552c
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableElapsed/test_series.py
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableElapsed/report.py >tmp/elapsed26.md
    cmp tmp/elapsed26.md Benchmarks/PortableElapsed/Results.md
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/audit.py replay Benchmarks/PortableOwnership/slot27.json.gz 36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21 bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98 >tmp/ownership27.json
    cmp tmp/ownership27.json Benchmarks/PortableOwnership/slot27-summary.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/report.py >tmp/ownership27.md
    cmp tmp/ownership27.md Benchmarks/PortableOwnership/Results.md
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/Slot28/driver.py replay Benchmarks/PortableOwnership/Slot28/slot28.json.gz df5bc99121a305258ae31121e5d8854683de56cae4be40dda64abbbe83332f8a 4b334c65762a2492c58da2cfd5729981a77f9eef872049497b19bbb62795046c >tmp/ownership28.json
    cmp tmp/ownership28.json Benchmarks/PortableOwnership/Slot28/slot28-summary.json
    GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/Slot28/results.py >tmp/ownership28.md
    cmp tmp/ownership28.md Benchmarks/PortableOwnership/Slot28/Results.md
    python3 -B Benchmarks/CilLimits/test_evidence.py
    python3 -B Experiments/DeveloperPreview/links.py
}

check_language() {
    dotnet build Monad.csproj -c Release -m:2 -v:q
    dotnet bin/Release/net10.0/Monad.dll test
    dotnet bin/Release/net10.0/Monad.dll test-boundaries --stress
    dotnet build Experiments/Editor/server -m:2 -c Release -v:q
    node Experiments/Editor/tests/host.cjs
    node Experiments/Editor/tests/grammar.cjs
    node Experiments/Editor/tests/giveReplay.cjs
    dotnet build Experiments/Bcl -m:2 -c Release -v:q
    dotnet run -c Release --project Experiments/LanguageChecks
    dotnet run -c Release --project Experiments/LanguageBreadth
    dotnet run -c Release --project Experiments/ExpressionChecks
    dotnet run -c Release --project Experiments/ContinuationChecks
    dotnet run -c Release --project Experiments/ScalarActivationChecks
    python3 -IB Experiments/TranslationChecks/LoopAdmission/check.py --quick
    dotnet run -c Release --project Experiments/EmbeddedChecks
    dotnet run -c Release --project Experiments/ScopedBorrows/Study
    python3 -B Experiments/ExpressionChecks/indexing.py
    python3 -B Experiments/ExpressionChecks/loops.py
    dotnet build Experiments/RequestHost -c Release -m:2 -v:q
    python3 -B Experiments/ExpressionChecks/dependency_modules.py
    python3 -B Experiments/ExpressionChecks/block_models.py
    python3 -B Experiments/ExpressionChecks/record_returns.py
    python3 -B Experiments/ExpressionChecks/captures.py
    python3 -B Experiments/ExpressionChecks/lambdas.py
    python3 -B Experiments/ExpressionChecks/arithmetic.py
    python3 -B Experiments/ExpressionChecks/compiler_order.py
    python3 -B Experiments/ExpressionChecks/contextual.py
    python3 -B Experiments/ExpressionChecks/primitives.py
    python3 -B Experiments/ExpressionChecks/characters.py
    python3 -B Experiments/ExpressionChecks/recovery.py
    python3 -B Experiments/ExpressionChecks/byte_constants.py
    python3 -B Experiments/ExpressionChecks/build_constants.py
    dotnet run -c Release --project Experiments/ConstantCollections/Audit -- --strict
    python3 -B Experiments/ConstantCollections/Clr/check.py
}

check_libraries() {
    build_tools Editor/server ScopedBorrows/Study
    python3 -B Experiments/TypesBcl/Binary/check.py
    python3 -B Experiments/TypesBcl/Binary/compact_check.py
    python3 -B Experiments/TypesBcl/Binary/chunked_check.py
    python3 -B Experiments/TypesBcl/radix_check.py
    python3 -B Experiments/TypesBcl/json_check.py
    python3 -B Experiments/TypesBcl/Parsing/check.py
    python3 -B Experiments/TypesBcl/Characters/check.py
    python3 -B Experiments/TypesBcl/ScalarText/check.py
    python3 -B Experiments/TypesBcl/ScalarText/substring_check.py
    python3 -B Experiments/TypesBcl/ScalarText/expansion_check.py
    python3 -B Experiments/TypesBcl/ScalarText/units_check.py
    python3 -B Experiments/TypesBcl/ScalarText/encoded_slices_check.py
    node Experiments/RecordRunner/transformRecords.cjs
    node Experiments/Editor/tests/replayActivations.cjs
    node Experiments/Editor/tests/activationLaunch.cjs
    node Experiments/Editor/tests/retainedActivations.cjs
    python3 -B Experiments/TypesBcl/typed.py
    python3 -B Experiments/ExpressionChecks/embedded.py
    python3 -B Experiments/ScopedBorrows/check.py
    python3 -B Benchmarks/Preview/Project/check.py
    dotnet run -c Release --project Experiments/TypesBcl
    dotnet run -c Release --project Experiments/IncursaTypes -- tmp/incursa-types.jsonl
    node Experiments/IncursaTypes/check.cjs tmp/incursa-types.jsonl
    python3 -B Experiments/IncursaCompatibility/check.py --compare
    python3 -B Experiments/IncursaCompatibility/CalendarShift/check.py --compare
    python3 -B Experiments/IncursaCompatibility/Pinned/check.py
    dotnet run -c Release --project Experiments/PlatformStudy
    dotnet run -c Release --project Experiments/PlatformStudy -- disputed-receipts
    dotnet run -c Release --project Experiments/PlatformRetry
    python3 -B Experiments/PlatformStudy/restart.py
    dotnet run -c Release --project Experiments/RefinementChecks
    dotnet run -c Release --project Experiments/UuidChecks
    dotnet run -c Release --project Experiments/DecimalChecks -- --vectors tmp/decimal.jsonl
    node Experiments/DecimalChecks/check.cjs tmp/decimal.jsonl
    dotnet run -c Release --no-build --project Experiments/DecimalChecks -- probes
    dotnet run -c Release --project Experiments/DispatchChecks -- tmp/dispatch.jsonl
    node Experiments/DecimalChecks/check.cjs tmp/dispatch.jsonl
    dotnet run -c Release --project Experiments/BorrowChecks
    python3 -B Experiments/BorrowChecks/escape.py
    dotnet build Experiments/IncrementalChecks -c Release -m:2 -v:q
    dotnet Experiments/IncrementalChecks/bin/Release/net10.0/IncrementalChecks.dll >tmp/incremental.json
    dotnet Experiments/IncrementalChecks/bin/Release/net10.0/IncrementalChecks.dll --groups >tmp/groups.json
    dotnet Experiments/IncrementalChecks/bin/Release/net10.0/IncrementalChecks.dll --invoice >tmp/invoice.json
    python3 -B Experiments/IncrementalChecks/replay.py tmp/incremental.json Benchmarks/Ninja/oracle.py
}

check_runtime() {
    build_tools Editor/server
    dotnet run -c Release --project Experiments/ModelChecks
    sh Experiments/ModelLanguage/check.sh
    dotnet run -c Release --project Experiments/BoundaryChecks
    dotnet run -c Release --project Experiments/EntryChecks
    dotnet run -c Release --project Experiments/SuspensionChecks
    dotnet run -c Release --project Experiments/WorkerChecks
    dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --riders
    dotnet run -c Release --no-build --project Experiments/WorkerChecks -- --dispatch
    sh Experiments/Fulfillment/verify.sh
    sh Experiments/ShippingQuote/verify.sh
    sh Experiments/LibraryDesk/verify.sh
    dotnet run -c Release --project Experiments/ResourceChecks
    dotnet run -c Release --project Experiments/RecordInputChecks
    dotnet run -c Release --project Experiments/CompositionChecks
    dotnet run -c Release --project Experiments/DecimalPipeline
    dotnet Experiments/ModelChecks/bin/Release/net10.0/ModelChecks.dll --browser >tmp/model-browser.json
    node Experiments/ModelChecks/browser.cjs <tmp/model-browser.json
    dotnet run -c Release --project Experiments/Library -- test
    python3 -IB Experiments/SelfHosting/check.py --no-build
    node Experiments/Editor/tests/giveReplay.cjs --compiler
    node Experiments/Editor/tests/recordTransformReplay.cjs
    node Experiments/Editor/tests/templateReplay.cjs
    ./give test Experiments/Editor/examples/Numbers.gv
    ./give test Experiments/Editor/examples/Squares.gv
    node Experiments/PlanViewer/check.cjs --model-only
    python3 -B Benchmarks/CilLimits/run.py --check
    python3 -B Benchmarks/LoweringAudit/test_audit.py
    python3 -B Experiments/MapChecks/check.py
    python3 -B Experiments/PipelineChecks/check.py
}

check_numeric() {
    build_tools NumericHost
    dotnet run --file Experiments/NumericHost/CompiledChecks.cs
    dotnet build Experiments/NumericWasmChecks -c Release -m:2 -v:q
    node Experiments/NumericWasmChecks/check.cjs Experiments/NumericWasmChecks/bin/Release/net10.0/NumericWasmChecks.dll
    node Experiments/NumericWasmChecks/typed.cjs
    node Experiments/BrowserIntegration/prepare.mjs "$choices/browser"
    node Experiments/BrowserIntegration/check.mjs "$choices/browser/bundle"
    node Experiments/NumericWasmChecks/choices.cjs "$choices/output"
    node Experiments/NumericWasmChecks/built.cjs "$choices/built"
    node Experiments/NumericWasmChecks/frozen.cjs "$choices/frozen"
    node Experiments/NumericWasmChecks/collections.cjs "$choices/collections"
    node Experiments/PipelineJS/columns-check.cjs
    node Experiments/PipelineJS/text-ranges.cjs "$choices/text-ranges"
    node Experiments/PipelineJS/byte-pages.cjs "$choices/byte-pages"
    node Experiments/PipelineJS/array-lengths.cjs "$choices/lengths"
    node Experiments/NumericWasmChecks/arrays.cjs "$choices/arrays"
    node Experiments/NumericWasmChecks/column-updates.cjs "$choices/column-updates"
    node Experiments/NumericWasmChecks/array-lengths.cjs "$choices/numeric-lengths"
    node Experiments/NumericWasmChecks/dictionary.cjs "$choices/dictionary"
    node Experiments/NumericWasmChecks/frozen-dictionary.cjs "$choices/frozen-dictionary"
    node Experiments/NumericWasmChecks/hash-dictionary.cjs "$choices/hash-dictionary"
    node Experiments/NumericWasmChecks/updates.cjs "$choices/updates"
    python3 -B Experiments/NumericHost/publish_paths.py
    python3 -B Experiments/NumericHost/check.py
    python3 -IB Experiments/TypesBcl/Binary/wrapping.py
    dotnet run -c Release --project Experiments/Web -- test
    python3 -IB Experiments/Web/check.py
    node Experiments/NumericWasmChecks/local-tee.cjs "$choices/local-tee"
    node Experiments/NumericWasmChecks/edit-joins.cjs "$choices/edit-joins"
    node Experiments/NumericWasmChecks/integral-edits.cjs "$choices/integral-edits"
    node Experiments/NumericWasmChecks/boolean-edits.cjs "$choices/boolean-edits"
    node Experiments/NumericWasmChecks/fixed-edits.cjs "$choices/fixed-edits"
    node Experiments/NumericWasmChecks/constant-row.cjs "$choices/constant-row"
    node Experiments/NumericWasmChecks/literal-truth.cjs "$choices/literal-truth"
    node Experiments/NumericWasmChecks/exclusive-demand.cjs "$choices/exclusive-demand"
    node Experiments/NumericWasmChecks/comparison-branch.cjs "$choices/comparison-branch"
    node Experiments/NumericWasmChecks/zero-comparison.cjs "$choices/zero-comparison"
    python3 -B Experiments/NumericHost/fixed_edits.py
    python3 -B Experiments/NumericHost/frozen.py
    python3 -B Experiments/NumericHost/dictionary.py
}

check_pipelines() {
    build_tools PlanWasm
    python3 -B Experiments/DeveloperPreview/check.py
    dotnet run -c Release --project Experiments/RecordBclChecks
    dotnet run -c Release --project Experiments/SegmentBclChecks
    dotnet run -c Release --project Experiments/ConditionChecks
    python3 -B Benchmarks/Discovery/segments.py --offline
    sh Experiments/LineChecks/run.sh
    sh Experiments/PipelineJS/check.sh
    python3 -B Experiments/RecordChecks/check.py
    node Experiments/PipelineJS/scalar-check.cjs
    node Experiments/PipelineJS/lines-check.cjs
    python3 -B Experiments/LanguageChecks/unified.py
    python3 -B Experiments/CompositionChecks/cli.py
    python3 -B Experiments/RecordInputChecks/cli.py
    python3 -B Experiments/RequestHost/check.py
    python3 -B Experiments/RequestHost/preview.py
    python3 -B Experiments/RequestHost/records.py
    python3 -B Experiments/RequestHost/retained_records.py
    python3 -B Experiments/ScaleChecks/replay.py
    python3 -B Experiments/ScaleChecks/compatibility.py
    python3 -B Experiments/ScaleChecks/records.py
    python3 -B Experiments/ScaleChecks/budgets.py
    dotnet run -c Release --project Experiments/ScaleChecks
}

check_semantics() {
    dotnet run -c Release --project Experiments/FrontendChecks
    python3 -B Experiments/LanguageBreadth/periods.py
    python3 -B Experiments/LanguageBreadth/access.py
    python3 -B Experiments/LanguageBreadth/blocks.py
    python3 -B Experiments/LanguageBreadth/completeness.py --require-updates --require-foreach
    python3 -B Experiments/LanguageBreadth/reminders.py
    build_tools SemanticChecks SemanticLoweringChecks
    dotnet Experiments/SemanticChecks/bin/Release/net10.0/SemanticChecks.dll
    dotnet Experiments/SemanticLoweringChecks/bin/Release/net10.0/SemanticLoweringChecks.dll
    python3 -B Experiments/LanguageLab/check.py
    python3 -B Experiments/LanguageLab/pairs.py
    python3 -B Experiments/LanguageLab/constants.py
    node Experiments/LanguageLab/editor/constants.cjs
    python3 -B Experiments/LanguageLab/forwarding.py
    python3 -B Experiments/LanguageLab/unions.py
    python3 -B Experiments/LanguageLab/derived.py
    build_tools SemanticRevisionChecks
    revision=Experiments/SemanticRevisionChecks/bin/Release/net10.0/SemanticRevisionChecks.dll
    for probe in identifiers projection visits profiles host-stack; do
        dotnet "$revision" --filter "$probe"
    done
    for probe in tokens text streams; do
        dotnet "$revision" --filter "$probe" --source "$PWD"
    done
    python3 -B Experiments/ConstantCollections/check.py
    dotnet run -c Release --project Experiments/FrozenModel
    dotnet run -c Release --project Experiments/FrozenOwnership
    dotnet run -c Release --project Experiments/FrozenContracts
    dotnet run -c Release --project Experiments/FrozenEffects
    dotnet run -c Release --project Experiments/RetainedEffects
    dotnet run -c Release --project Experiments/EffectChecks
    python3 -B Experiments/EffectChecks/check-cli.py
    python3 -B Experiments/EffectChecks/serve.py
    dotnet run -c Release --project Experiments/ScopedEffects
    dotnet run -c Release --project Experiments/PaymentEffects
    dotnet run -c Release --project Experiments/PureEffects
    python3 -B Experiments/TotalityCases/check.py
    python3 -B Experiments/TotalityCases/Analysis/check.py
    dotnet run -c Release --project Experiments/SafetyChecks
    python3 -B Experiments/SafetyChecks/cli.py
    dotnet run -c Release --project Experiments/GenericChecks
    dotnet run -c Release --project Experiments/GenericRecordChecks
    dotnet run -c Release --project Experiments/GenericOperationChecks
    dotnet run -c Release --project Experiments/GenericForeachChecks
    dotnet run -c Release --project Experiments/GenericExamples
    dotnet run -c Release --project Experiments/GenericScopeChecks
    dotnet run -c Release --project Experiments/GenericImportSyntax
    dotnet run -c Release --project Experiments/GenericImports -- --page examples/collections/Page.gv
    dotnet run -c Release --project Experiments/GenericModuleChecks
    dotnet run -c Release --project Experiments/GenericPairSyntax
    dotnet run -c Release --project Experiments/PairOpenChecks
    dotnet run -c Release --project Experiments/GenericPairModules -- --dictionary examples/collections/Dictionary.gv
    dotnet run -c Release --project Experiments/DictionaryExamples
    DOTNET_GCHeapHardLimit=0x20000000 dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --large-index
    dotnet run -c Release --project Experiments/TheoremSyntax
    dotnet run -c Release --project Experiments/SpecializationChecks
    dotnet run -c Release --project Experiments/LibraryProofChecks
    python3 -B Experiments/TranslationChecks/check.py "$choices/translations"
    python3 -B Experiments/TranslationChecks/limits.py "$choices/translation-limits"
    python3 -B Experiments/TranslationChecks/ranges.py "$choices/translation-ranges"
    python3 -B Experiments/TranslationChecks/ordinals.py "$choices/ordinals"
}

check_collections() {
    dotnet run -c Release --project Experiments/ArraySyntax
    dotnet run -c Release --project Experiments/ArrayChecks
    python3 -IB Experiments/ArrayChecks/components.py
    dotnet build Experiments/MetalHost -c Release -m:1 -p:GiveDeviceMode=cpu
    python3 -IB Experiments/MetalHost/nested_rows.py --cpu-only
    dotnet run -c Release --project Experiments/ArrayLoopChecks
    dotnet run -c Release --project Experiments/ArrayExamples
    dotnet run -c Release --project Experiments/OwnedColumnChecks
    dotnet run -c Release --project Experiments/CollectionStorageChecks
    dotnet run -c Release --project Experiments/LinearColumnChecks
    sh Experiments/OrderedHelperChecks/run.sh
    dotnet run -c Release --project Experiments/TypesBcl/Http
    dotnet run -c Release --project Experiments/TypesBcl/DomainChecks
    dotnet run -c Release --project Experiments/TypesBcl/Streams -- "$choices"
    dotnet run -c Release --project Experiments/ColumnModelChecks
    dotnet run -c Release --project Experiments/ColumnRunnerChecks
    python3 -B Experiments/LanguageChecks/columns/check.py
    dotnet run -c Release --project Experiments/SharedExamples
    python3 -B Experiments/SharedExamples/cli.py
    python3 -B Experiments/ExpressionChecks/generics.py
    python3 -B Experiments/ExpressionChecks/arrays.py
    python3 -B Experiments/TypesBcl/ArrayDomainProbes/check.py
    python3 -B Experiments/TypesBcl/ArrayDomainProbes/templates.py
    python3 -B Experiments/TypesBcl/ArrayDomainProbes/fastdigits.py
    python3 -B Experiments/TypesBcl/ArrayDomainProbes/projected.py
    python3 -B Experiments/ExpressionChecks/typed_locals.py
    python3 -B Experiments/ExpressionChecks/list_sources.py
    python3 -B Experiments/ExpressionChecks/projected_foreach.py
    python3 -B Experiments/ExpressionChecks/collection_sources.py
    python3 -B Experiments/ExpressionChecks/inference_sources.py
    python3 -B Experiments/ExpressionChecks/peer_sources.py
    python3 -B Experiments/ExpressionChecks/nested_sources.py
    python3 -B Experiments/ExpressionChecks/record_transforms.py
    python3 -B Experiments/ExpressionChecks/extended_sources.py
    python3 -B Experiments/ExpressionChecks/serial_boundaries.py
    python3 -B Experiments/ExpressionChecks/private_contracts.py
    python3 -B Experiments/ExpressionChecks/text_joins.py
}

check_contracts() {
    dotnet run -c Release --project Experiments/ConsoleChecks
    python3 -B Experiments/ConsoleChecks/check.py
    python3 -IB Experiments/LanguageChecks/console_imports.py
    dotnet build Experiments/PlanWasm -c Release -m:2 -nr:false -v:q
    node Experiments/ConsolePortable/build.cjs "$choices/console"
    node Experiments/ConsolePortable/check.cjs "$choices/console"
    python3 -B Experiments/ConsolePortable/terminal.py "$choices/console"
    python3 -B Experiments/ExpressionChecks/pairs.py
    python3 -B Experiments/ExpressionChecks/record_modules.py
    python3 -B Experiments/ExpressionChecks/theorem_modules.py
    python3 -B Experiments/ExpressionChecks/predicate_modules.py
    python3 -B Experiments/ExpressionChecks/theorem_bundles.py
    python3 -B Experiments/ExpressionChecks/record_bundles.py
    node Experiments/PipelineJS/record-state.cjs
    dotnet run -c Release --project Experiments/UpdateSyntax
    dotnet run -c Release --project Experiments/UpdateChecks
    python3 -B Experiments/ExpressionChecks/update_modules.py
    python3 -B Experiments/ExpressionChecks/updates.py
    python3 -B Experiments/FastId/dictionary.py
    python3 -B Experiments/FastId/frozen.py
    python3 -B Experiments/FastId/specialize.py
    python3 -B Experiments/CollectionContracts/check.py
    python3 -B Experiments/CollectionContracts/receipt.py
    python3 -B Experiments/CollectionContracts/guarded.py
    python3 -B Experiments/CollectionContracts/keyed.py
    python3 -B Experiments/CollectionContracts/readings.py
    python3 -B Experiments/CollectionContracts/labels.py
    python3 -B Experiments/CollectionContracts/picks.py --omit
    python3 -B Experiments/CollectionContracts/stops.py --omit
    python3 -B Experiments/CollectionContracts/shipping.py
    python3 -B Experiments/CollectionContracts/parcel_invoice.py
    python3 -B Experiments/CollectionContracts/reservations.py
    python3 -B Experiments/CollectionContracts/loading_fees.py
    python3 -B Experiments/CollectionContracts/warehouse.py
    python3 -B Experiments/CollectionContracts/stock_history.py
    python3 -B Experiments/CollectionContracts/bin_card.py
    python3 -B Experiments/CollectionContracts/tariff.py
    python3 -B Experiments/CollectionContracts/platforms.py
    python3 -B Experiments/CollectionContracts/departures.py
    python3 -B Experiments/CollectionContracts/locker_log.py
    python3 -B Experiments/CollectionContracts/last_reading.py
    python3 -B Experiments/CollectionContracts/digit_inference.py
    dotnet run -c Release --project Experiments/BuildInputs
    dotnet run -c Release --project Experiments/FrozenCollectionChecks
    python3 -B Experiments/FrozenCollectionChecks/cli.py
    python3 -B Experiments/FrozenCollectionChecks/large.py
    node Experiments/PipelineJS/typed-source.cjs "$choices/typed"
    dotnet build Experiments/FrozenTableChecks -c Release -m:2 -v:q
    dotnet Experiments/FrozenTableChecks/bin/Release/net10.0/FrozenTableChecks.dll >tmp/frozen-table.log
    python3 -B Experiments/FrozenTableChecks/check.py tmp/frozen-table.log
    node Experiments/PipelineJS/frozen-check.cjs tmp/frozen-table.log
    node Experiments/PipelineJS/frozen-loop-check.cjs
    node Experiments/PipelineJS/collections-check.cjs
    python3 -B Experiments/FrozenTableChecks/build.py
    dotnet build Experiments/FrozenResources -c Release -m:2 -v:q
    dotnet Experiments/FrozenResources/bin/Release/net10.0/FrozenResources.dll --manifest >tmp/frozen-manifest.json
    python3 -B Experiments/FrozenResources/check_manifest.py tmp/frozen-manifest.json
    dotnet build Experiments/FrozenReads -c Release -m:2 -v:q
    dotnet Experiments/FrozenReads/bin/Release/net10.0/FrozenReads.dll >tmp/frozen-reads.log
    python3 -B Experiments/FrozenReads/check_reads.py tmp/frozen-reads.log
    dotnet Experiments/FrozenReads/bin/Release/net10.0/FrozenReads.dll --pool >tmp/frozen-pool.log
    python3 -B Experiments/FrozenReads/check_pool.py tmp/frozen-pool.log
    python3 -B Experiments/StringConstants/check.py
}

check_services() {
    build_tools NumericHost
    python3 -B Benchmarks/Preview/check.py
    python3 -B Benchmarks/Preview/Demand/measure.py --smoke
    python3 -B Experiments/LanguageChecks/test_migrate.py
    dotnet build Experiments/LocalRequests -c Release -m:2 -v:q
    python3 -IB Experiments/LanguageChecks/lessons.py
    python3 -IB Experiments/LanguageChecks/linked_trace.py
    python3 -IB Experiments/LanguageChecks/linked_build.py
    python3 -IB Experiments/LanguageChecks/explain_binding.py
    python3 -IB Experiments/LanguageChecks/thermal_range.py
    python3 -IB Experiments/LanguageChecks/thermal_build.py --targets --requests Experiments/LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll
    python3 -B Experiments/LanguageChecks/modules.py Experiments/Library/bin/Release/net10.0/Monad.Library.dll
    sh Experiments/PrefixChecks/run.sh
    sh Experiments/AsyncChecks/run.sh
    sh Experiments/ServiceParity/check.sh
    dotnet run -c Release --project Experiments/ContextBoundaryChecks
    dotnet run -c Release --project Experiments/SequenceTraceChecks
    dotnet run -c Release --project Experiments/ProviderContractChecks
    sh Benchmarks/LogScan/run.sh --check
    python3 -B Experiments/Computation/check.py
}

check_packages() {
    build_tools NumericHost
    python3 -B Experiments/NumericHost/projects.py --no-build --check-packages
}

tools_ready=false
choices=
for suite do
    if [ "$selected" != all ] && [ "$selected" != "$suite" ]; then
        continue
    fi
    echo "Checking $suite"
    # Several probes invoke these assemblies directly, including through
    # imported helpers. Build them once per checkout before the first consumer.
    case "$suite" in
        evidence|language) ;;
        *)
            if [ "$tools_ready" = false ]; then
                build_tools Library RecordRunner RequestHost ModelLanguage/Tool
                tools_ready=true
            fi ;;
    esac
    case "$suite" in
        numeric|semantics|collections|contracts)
            if [ -z "$choices" ]; then
                choices=$(mktemp -d "$PWD/tmp/numeric-choices.XXXXXXXX")
            fi ;;
    esac
    "check_$suite"
    echo "PASS $suite"
    if [ "$selected" != all ]; then exit 0; fi
done
if [ "$selected" != all ]; then
    echo "Unknown suite '$selected'. Choose from $*." >&2
    exit 2
fi
echo 'PASS architecture, language, execution and deployment'
