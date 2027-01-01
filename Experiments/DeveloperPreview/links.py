# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check local links in the release path, including the operational briefs."""
from functools import lru_cache
from pathlib import Path
import re
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[2]
LIBRARIES = "Experiments/DeveloperPreview/Libraries.md"
GUIDES = (
    "AGENTS.md", "ROADMAP.md", "docs/README.md", "docs/north-star.md",
    *(path.relative_to(ROOT).as_posix() for path in sorted((ROOT / "docs").glob("*/*.md"))),
    "GIVE_SCORECARD.md", "GIVE_ROADMAP.md",
    LIBRARIES, "Experiments/Editor/Inventory.md", "examples/collections/sets/README.md",
    "Experiments/DeveloperPreview/Async.md",
    "Experiments/LibraryDesk/README.md", "Experiments/LibraryDesk/Museum/README.md",
    "Experiments/ShippingQuote/README.md",
    "Experiments/SuspensionChecks/README.md", "Experiments/Fulfillment/README.md",
    "Benchmarks/BalanceSuspension/Admission.md",
    "Benchmarks/BalanceSuspension/Protocol.md",
    "Benchmarks/BalanceSuspension/Verification.md",
    "Benchmarks/BalanceSuspension/Slot30.md",
    "Benchmarks/CalendarFollowup/Results.md",
    "Experiments/CollectionContracts/Guarded.md",
    "Experiments/CollectionContracts/KeyedRows.md",
    "Experiments/CollectionContracts/Readings.md",
    "Experiments/SelfHosting/README.md",
    "Experiments/GenericForeachChecks/README.md",
    "Experiments/OfflineKit/README.md", "Experiments/OfflineKit/Start.md", "Experiments/OfflineKit/Native.md",
    "Experiments/LinearColumnChecks/README.md", "examples/bitset/README.md",
    "Experiments/LanguageChecks/Modules.md",
    "Experiments/TypesBcl/ScalarText/Units.md", "Experiments/TypesBcl/ScalarText/Cursor.md",
    "Experiments/TypesBcl/ScalarText/Substring.md",
    "Experiments/DecimalChecks/README.md",
    "Benchmarks/ServiceIntegrated/Slot23.md",
    "Benchmarks/ServiceLoad/Slot24/Slot24.md",
    "Benchmarks/ServiceJoinRun/Slot25.md",
    "Benchmarks/PortableTransfer/Protocol.md",
    "Benchmarks/PortableTransfer/Results.md",
    "Benchmarks/PortableElapsed/Results.md",
    "Benchmarks/PortableOwnership/Protocol.md",
    "Benchmarks/PortableOwnership/Results.md",
    "Benchmarks/PortableOwnership/Slot28/Protocol.md",
    "Benchmarks/PortableOwnership/Slot28/Results.md",
    "Experiments/TypesBcl/ScalarText/EncodedSlices.md",
    "examples/collections/readings/README.md",
    "Benchmarks/ServiceSources/README.md",
    "Benchmarks/ServiceFollowup/README.md",
    "Benchmarks/ServiceAttribution/README.md",
    "Benchmarks/ServiceLatency/README.md",
    "Benchmarks/ServiceVariants/README.md",
    "Benchmarks/ServiceVariants/Tier20/README.md",
    "Benchmarks/ServiceVariants/Tier20/Results.md",
    "Benchmarks/ServiceBalance/README.md",
    "Benchmarks/ServiceBalance/Descriptor.md",
    "Benchmarks/ServiceClosed/README.md",
    "Benchmarks/ServiceDirectory/README.md",
    "Benchmarks/ServiceIntegrated/Protocol.md",
    "Experiments/ProviderContractChecks/README.md",
    "Experiments/SequenceTraceChecks/README.md",
    "Experiments/ServiceParity/README.md",
    "Experiments/ServiceParity/Dual/README.md",
    "Experiments/ContextBoundaryChecks/README.md",
    "Experiments/AsyncChecks/README.md",
    "Experiments/TypesBcl/Radix/README.md", "Experiments/TypesBcl/Json/README.md",
    "Experiments/TypesBcl/Streams/README.md",
    "Experiments/TypesBcl/ScalarText/README.md",
    "Experiments/TypesBcl/Http/README.md",
    "Experiments/TypesBcl/Binary/Chunked.md",
    "Experiments/OrderedHelperChecks/README.md",
    "Experiments/IncursaCompatibility/Pinned/README.md",
    "Experiments/Editor/DEBUGGING.md", "Experiments/Editor/LocalHttp.md",
    "Experiments/LanguageChecks/README.md", "examples/learn/Units.md",
    "Experiments/UpdateChecks/README.md",
    "Experiments/LibraryProofChecks/README.md", "Experiments/TheoremSyntax/README.md",
    "examples/collections/Theorems.md", "examples/collections/predicates/README.md",
    "Experiments/TranslationChecks/README.md", "Experiments/TranslationChecks/LibraryProofs.md",
    "Experiments/TranslationChecks/LoopAdmission/README.md", "Experiments/TranslationChecks/Grouped/README.md",
    "Experiments/TranslationChecks/Progress/README.md",
    "Experiments/FastId/specialize.md", "Experiments/SpecializationChecks/README.md", "examples/fares/README.md",
    "examples/fares/Loop.md", "Experiments/MapExecution/LoopReuse.md",
    "GENERICS_PROGRESS.md", "LANGUAGE_DESIGN.md", "Experiments/LanguageBreadth/README.md", "Experiments/LanguageBreadth/Surface.md",
    "Experiments/ExpressionChecks/Batch.md", "Experiments/ExpressionChecks/Ranges.md",
    "Experiments/LanguageBreadth/CompilerOrder.md", "Experiments/LanguageBreadth/Give101.md",
    "Experiments/ConsoleChecks/README.md", "Experiments/ConsolePortable/README.md",
    "Experiments/LanguageBreadth/Blocks.md", "Experiments/ExpressionChecks/Lambdas.md",
    "Experiments/ExpressionChecks/Arithmetic.md", "Experiments/EmbeddedLanguages/README.md",
    "Experiments/LanguageBreadth/ExpressionDesign.md", "Experiments/LanguageBreadth/GenericsAndCollections.md",
    "Experiments/ScaleChecks/README.md", "examples/access/README.md",
    "Experiments/TypesBcl/DomainChecks/README.md", "examples/refinements/Postage/README.md",
    "SCALABILITY.md", "Experiments/LanguageBreadth/Limits.md", "Experiments/ModelLanguage/Loops.md",
    "Experiments/ModelLanguage/Blocks.md",
    "Experiments/Computation/LanguageCoverage.md", "Experiments/EntryChecks/README.md",
    "Experiments/ScopedBorrows/README.md", "Experiments/TypesBcl/README.md", "Experiments/TypesBcl/Binary/README.md",
    "Experiments/TypesBcl/Parsing/README.md", "Experiments/TypesBcl/Characters/README.md",
    "examples/fastid/library/README.md", "Experiments/ConstantCollections/README.md",
    "Experiments/ConstantCollections/Audit/README.md",
    "Experiments/FrozenModel/README.md", "Experiments/FrozenOwnership/README.md",
    "Experiments/FrozenContracts/README.md", "Experiments/FrozenEffects/README.md",
    "Experiments/Computation/Frozen/README.md", "Experiments/Computation/Frozen/Collections/README.md",
    "Experiments/FrozenResources/README.md", "Experiments/FrozenResources/Manifest.md",
    "Experiments/FrozenReads/README.md", "Experiments/FrozenReads/SharedPool.md",
    "Experiments/EffectChecks/README.md",
    "Experiments/RetainedEffects/README.md", "Experiments/ScopedEffects/README.md", "Experiments/PaymentEffects/README.md",
    "Experiments/GenericRecordChecks/README.md", "Experiments/GenericOperationChecks/README.md",
    "Experiments/GenericScopeChecks/README.md", "Experiments/GenericImports/README.md",
    "Experiments/SharedExamples/README.md", "examples/fastid/shared/README.md",
    "Experiments/ModelLanguage/Checks/RealPackages.md",

    "examples/collections/README.md", "examples/collections/growth/README.md",
    "examples/collections/batches/README.md", "examples/collections/trivia/README.md",
    "examples/collections/orders/README.md", "Experiments/ArrayChecks/Components.md",
    "Experiments/ArrayChecks/alternatives/README.md", "examples/collections/assembly/README.md",
    "Experiments/ArrayChecks/parcels/README.md",
    "examples/collections/inventory/README.md",
    "examples/collections/words/README.md", "examples/collections/ids/README.md",
    "examples/collections/receiving/README.md", "examples/collections/buckets/README.md",
    "examples/collections/inventory/reuse/README.md", "examples/collections/inventory/movements/README.md",
    "examples/collections/inventory/grow/README.md", "examples/collections/inventory/bins/README.md",
    "examples/collections/inventory/bins/typed/README.md",
    "examples/collections/inventory/bins/typed/frozen/README.md",
    "examples/collections/inventory/bins/supply/README.md",
    "examples/collections/inventory/bins/supply/order/README.md",
    "Experiments/WorkerChecks/README.md",
    "Experiments/WorkerChecks/Dispatch.md",
    "Experiments/DictionaryExamples/README.md", "examples/fastid/dictionary/README.md",
    "Experiments/PairOpenChecks/README.md", "Experiments/CollectionContracts/README.md",
    "Experiments/DictionaryExamples/DenseIndexChecks.md", "examples/fastid/frozen/README.md",
    "Experiments/OwnedColumnChecks/README.md", "Experiments/ColumnModelChecks/README.md",
    "Experiments/ColumnRunnerChecks/README.md", "Experiments/PipelineJS/Columns.md",
    "Experiments/ArrayExamples/README.md", "Experiments/ArrayLoopChecks/README.md",
    "Experiments/ArrayChecks/README.md", "examples/fastid/array/README.md",
    "Experiments/GenericExamples/README.md", "examples/fastid/seventh/README.md",
    "Experiments/SafetyChecks/README.md", "Experiments/SafetyChecks/ColumnStudy.md",
    "Experiments/SafetyChecks/FrozenLookupStudy.md", "Experiments/GenericChecks/README.md",
    "Experiments/TotalityCases/README.md", "Experiments/TotalityCases/Analysis/README.md",
    "Experiments/BuildInputs/README.md", "Experiments/PipelineJS/Frozen.md",
    "Experiments/PipelineJS/Collections.md", "Experiments/Computation/Frozen/Collections/Many.md", "examples/tables/README.md", "examples/tables/Typed.md",
    "Experiments/PureEffects/README.md", "Experiments/ConstantCollections/Clr/README.md",
    "Experiments/Computation/StringConstants.md", "Experiments/StringConstants/README.md",
    "Experiments/LanguageLab/README.md", "examples/reminders/README.md", "Experiments/Editor/README.md",
    "examples/pricing/README.md", "examples/invoice/README.md", "examples/fastid/README.md", "examples/fastid/primitives/README.md",
    "examples/receivers/README.md", "examples/learn/Text.md",
    "Benchmarks/MatchedMore/Authoring.md", "Benchmarks/MatchedMore/README.md",
    "Benchmarks/CivilControls/README.md", "Benchmarks/CivilControls/Protocol.md",
    "docs/third-party.md", "Benchmarks/README.md", "Experiments/Apps/README.md", "Experiments/SpecAttest/README.md",
    "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "SECURITY.md", "CONTRIBUTOR-AGREEMENT.md",
    "README.md", "NORTH_STAR.md", "PERSISTENT_MODE.md", "GIVE_PROGRESS.md",
    "Experiments/Computation/Boundaries.md", "Experiments/Computation/ModelBrief.md", "examples/learn/Language 101.md",
    "examples/learn/Temperature/README.md", "examples/learn/TileShop/README.md",
    "examples/learn/ConsoleLibrary/README.md", "examples/learn/LabelStudio/README.md",
    "examples/periods/README.md", "examples/periods/Reschedule.md", "examples/print/README.md",
    "Experiments/DeveloperPreview/README.md", "Experiments/DeveloperPreview/Language.md",
    "Experiments/DeveloperPreview/Release.md", "Experiments/DeveloperPreview/Matrix.md", "Experiments/ModelLanguage/README.md",
    "Experiments/ModelLanguage/Profile.md", "Experiments/ModelLanguage/Results.md",
    "Experiments/ModelLanguage/Owned.md", "Experiments/ModelLanguage/Linked.md", "Experiments/ModelLanguage/Format.md",
    "Experiments/ModelLanguage/Text.md", "Experiments/Computation/ApplicationBoundaries.md",
    "Experiments/PipelineJS/Scalar.md", "Experiments/LanguageChecks/Language.md", "Experiments/RecordInputChecks/README.md",
    "Experiments/Library/README.md", "Experiments/Library/Cil.md", "Experiments/PlanViewer/README.md",
    "Experiments/MetalHost/README.md",
    "Experiments/MetalHost/Loops.md", "Experiments/MetalHost/Grouped.md",
    "Experiments/NumericHost/README.md", "Experiments/RequestHost/README.md", "Experiments/Web/README.md",
    "Experiments/Computation/ScalarProof.md", "Benchmarks/Matched/README.md",
    "Benchmarks/Matched/Findings.md", "Benchmarks/Matched/Protocol.md", "Benchmarks/Matched/Bridge/Protocol.md",
    "Benchmarks/MatchedDelta/README.md", "Benchmarks/MatchedDelta/Protocol.md",
    "Benchmarks/MatchedNext/README.md", "Benchmarks/MatchedNext/Protocol.md",
    "Benchmarks/MatchedNext/Service/README.md", "Benchmarks/MatchedNext/Service/Protocol.md",
    "Benchmarks/MatchedView/README.md", "Benchmarks/CilLimits/Results.md",
    "Benchmarks/CilLimits/README.md", "Benchmarks/LoweringAudit/README.md",
    "Benchmarks/Preview/README.md", "Benchmarks/Preview/Protocol.md", "Benchmarks/Preview/Results.md",
    "Benchmarks/Preview/Integrated.md"
)


@lru_cache(None)
def headings(path):
    text = path.read_text(encoding="utf-8")
    names = re.findall(r"^#{1,6} (.*)$", text, re.MULTILINE)
    return {re.sub(r"[^\w -]", "", h.lower()).replace(" ", "-") for h in names}


def check_library_signatures(doc, failures):
    """Check the linked, verbatim Give declarations in the API tables."""
    signatures = {}
    for line, row in enumerate(doc.read_text(encoding="utf-8").splitlines(), 1):
        for signature, url in re.findall(r"\[`(public [^`]+)`\]\(([^)]+)\)", row):
            source = (doc.parent / unquote(url)).resolve()
            if not source.is_relative_to(ROOT) or source.suffix != ".gv" or not source.is_file():
                failures.append(f"{LIBRARIES}:{line} expected a Give source file for {signature}")
                continue
            if source not in signatures:
                signatures[source] = {
                    " ".join(s.split()) for s in re.findall(
                        r"^public\s+[^{};]+(?=\{)", source.read_text(encoding="utf-8"), re.MULTILINE)
                }
            if " ".join(signature.split()) not in signatures[source]:
                failures.append(f"{LIBRARIES}:{line} missing declaration in {url}: {signature}")
    if not signatures:
        failures.append(f"{LIBRARIES} has no linked public declarations")


def check():
    failures, links = [], {}
    for name in GUIDES:
        doc = ROOT / name
        if not doc.is_file():
            failures.append("Missing guide " + name)
            continue
        links[name] = set()
        if name == LIBRARIES:
            check_library_signatures(doc, failures)
        fenced = False
        for line, value in enumerate(doc.read_text(encoding="utf-8").splitlines(), 1):
            if value.startswith("```"):
                fenced = not fenced
            if fenced:
                continue
            for url in re.findall(r"\[[^\]]*\]\(([^)]+)\)", value):
                link = urlsplit(url)
                if link.scheme in {"https", "http", "mailto"}:
                    continue
                dest = (doc.parent / unquote(link.path)).resolve() if link.path else doc
                if not dest.is_relative_to(ROOT) or not dest.exists():
                    failures.append(f"{name}:{line} missing {url}")
                    continue
                links[name].add(dest.relative_to(ROOT).as_posix())
                if link.fragment:
                    page = dest / "README.md" if dest.is_dir() else dest
                    if not page.is_file() or unquote(link.fragment) not in headings(page):
                        failures.append(f"{name}:{line} missing heading {url}")
    for source, targets in {
        "README.md": ["ROADMAP.md", "docs/north-star.md", "docs/design", "docs/decisions/README.md",
                      "docs/third-party.md",
                      "Experiments/OfflineKit/README.md", "docs/decisions/0001-compilation.md",
                      "NORTH_STAR.md", "PERSISTENT_MODE.md", "GIVE_ROADMAP.md", "Experiments/DeveloperPreview"],
        "AGENTS.md": ["ROADMAP.md", "docs/north-star.md", "docs/design", "docs/decisions/README.md"],
        "GIVE_ROADMAP.md": ["ROADMAP.md", "docs/north-star.md", "docs/design/README.md",
                            "docs/decisions/README.md", "Experiments/OfflineKit/README.md"],
        "Experiments/DeveloperPreview/Language.md": ["docs/decisions/README.md", "docs/design/README.md",
                                                    "docs/decisions/0001-compilation.md", "Experiments/OfflineKit/README.md"],
        "GIVE_PROGRESS.md": ["NORTH_STAR.md", "PERSISTENT_MODE.md", "Experiments/Computation/ModelBrief.md",
                             "LANGUAGE_DESIGN.md", "Experiments/Computation/LanguageCoverage.md"],
        "LANGUAGE_DESIGN.md": ["docs/decisions/README.md", "docs/design/README.md", "docs/specs/composition.md",
                               "Experiments/Computation/LanguageCoverage.md", "examples/invoice/Invoice.gv"],
        "Experiments/DeveloperPreview/Matrix.md": ["NORTH_STAR.md"]
    }.items():
        for target in targets:
            if target not in links.get(source, ()):
                failures.append(f"{source} must link to {target}")
    if failures:
        raise SystemExit("\n".join(failures))
    print("PASS", len(GUIDES), "release guides and", sum(map(len, links.values())), "local link destinations")


if __name__ == "__main__":
    check()
