# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check evaluated .NET 10 Release dependencies and source ownership without restoring."""
import copy
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
# Direct compile references only. A build-only tool is checked separately.
PROJECTS = {
    "model": ("Experiments/Computation/Monad.Computation.csproj", ()),
    "codec": ("Experiments/ModelLanguage/Codec/Monad.ModelLanguage.csproj", ("model",)),
    "modeltool": ("Experiments/ModelLanguage/Tool/ModelTool.csproj", ("codec",)),
    "scale": ("Experiments/ScaleChecks/ScaleChecks.csproj", ("compiler", "map", "codec")),
    "modelchecks": ("Experiments/ModelLanguage/Checks/ModelLanguageChecks.csproj", ("codec", "map")),
    "runtime": ("Experiments/Runtime/Monad.Runtime.csproj", ()),
    "compiler": ("Compiler/Monad.Compiler.csproj", ("model", "map")),
    "scopedmodel": ("Experiments/ScopedBorrows/Model/ScopedModel.csproj", ("model",)),
    "scopedstudy": ("Experiments/ScopedBorrows/Study/ScopedStudy.csproj",
                    ("scopedmodel", "compiler", "codec", "map", "runtime")),
    "simulation": ("Simulation/Monad.Simulation.csproj", ("compiler",)),
    "cli": ("Monad.csproj", ("compiler", "simulation")),
    "embedded": ("Experiments/EmbeddedLanguages/Monad.EmbeddedLanguages.csproj", ("compiler",)),
    "embeddedchecks": ("Experiments/EmbeddedChecks/EmbeddedChecks.csproj", ("compiler", "embedded")),
    "editor": ("Experiments/Editor/server/Monad.LanguageServer.csproj", ("compiler", "simulation", "embedded")),
    "apps": ("Experiments/Apps/Apps.csproj", ("compiler", "simulation")),
    "web": ("Experiments/Web/Web.csproj", ("apps",)),
    "choice": ("Experiments/LiveChoice/LiveChoice.csproj", ("compiler", "simulation")),
    "library": ("Experiments/Library/Library.csproj", ("compiler", "runtime")),
    "offline-tool": ("Experiments/OfflineKit/Tool/Tool.csproj", ("library",)),
    "offline-console": ("Experiments/OfflineKit/ConsolePlayer/ConsolePlayer.csproj", ("map",)),
    "offline-player": ("Experiments/OfflineKit/Player/Player.csproj", ("map",)),
    "map": ("Experiments/MapExecution/Monad.MapExecution.csproj", ("model", "runtime")),
    "entry-checks": ("Experiments/EntryChecks/EntryChecks.csproj", ("map",)),
    "suspension": ("Experiments/SuspensionChecks/SuspensionChecks.csproj", ("map",)),
    "workers": ("Experiments/WorkerChecks/WorkerChecks.csproj", ("compiler",)),
    "fulfillment": ("Experiments/Fulfillment/Host/FulfillmentHost.csproj", ("map",)),
    "fulfillment-checks": ("Experiments/Fulfillment/Checks/FulfillmentChecks.csproj", ("fulfillment",)),
    "local-requests": ("Experiments/LocalRequests/GiveLocalRequests.csproj", ("fulfillment", "compiler")),
    "http-debug": ("Experiments/Editor/HttpDebug/GiveHttpDebug.csproj", ("compiler", "map")),
    "async-probe": ("Experiments/Editor/tests/asyncHost/AsyncHost.csproj", ("compiler", "map")),
    "stream": ("Experiments/StreamExecution/Monad.StreamExecution.csproj", ("model", "runtime")),
    "runner": ("Experiments/PlanRunner/PlanRunner.csproj", ("model",)),
    "scheduler": ("Benchmarks/Scheduler/Scheduler.csproj", ("model",)),
    "tasks": ("Benchmarks/TaskBench/TaskBench.csproj", ("model",)),
    "dedup": ("Benchmarks/Dedup/Dedup.csproj", ()),
    "platform": ("Experiments/PlatformStudy/PlatformStudy.csproj", ("compiler", "map")),
    "scalar-activation": ("Experiments/ScalarActivationChecks/ScalarActivationChecks.csproj", ("compiler", "map")),
    "platform-retry": ("Experiments/PlatformRetry/PlatformRetry.csproj", ("compiler", "map")),
    "request": ("Experiments/RequestHost/RequestHost.csproj", ("map",)),
    "numeric": ("Experiments/NumericHost/NumericHost.csproj", ("map",)),
    "incremental": ("Experiments/IncrementalChecks/IncrementalChecks.csproj", ("map",)),
    "languagelab": ("Experiments/LanguageLab/LanguageLab.csproj", ("compiler",)),
    "strings": ("Experiments/StringConstants/StringConstants.csproj", ("compiler", "map")),
    "breadth": ("Experiments/LanguageBreadth/LanguageBreadth.csproj", ("compiler", "map")),
    "console-checks": ("Experiments/ConsoleChecks/ConsoleChecks.csproj", ("compiler", "map")),
    "language": ("Experiments/LanguageChecks/LanguageChecks.csproj", ("apps", "map")),
    "projectprobe": ("Benchmarks/Preview/Project/ProjectProbe.csproj", ("compiler", "map")),
    "domainmeasure": ("Benchmarks/Preview/Domain/Measure/Measure.csproj", ("map",)),
    "handwritten": ("Benchmarks/Preview/Domain/Handwritten/Handwritten.csproj", ()),
    "calendarcontrol": ("Benchmarks/Preview/Service/CalendarControl.csproj", ("map",)),
    "demand": ("Benchmarks/Preview/Demand/Demand.csproj", ("map", "recordbcl")),
    "borrows": ("Experiments/BorrowChecks/BorrowChecks.csproj", ("runtime",)),
    "slices": ("Experiments/SegmentBclChecks/SegmentBclChecks.csproj", ("recordbcl",)),
    "recordbcl": ("Experiments/RecordBcl/RecordBcl.csproj", ()),
    "records": ("Experiments/RecordRunner/RecordRunner.csproj", ("map", "recordbcl")),
    "logscan": ("Benchmarks/LogScan/LogScan.csproj", ("runtime", "recordbcl")),
    "build-inputs": ("Experiments/BuildInputs/BuildInputs.csproj", ("compiler", "map")),
    "array-examples": ("Experiments/ArrayExamples/ArrayExamples.csproj", ("compiler",)),
    "array-loops": ("Experiments/ArrayLoopChecks/ArrayLoopChecks.csproj", ("compiler",)),
    "update-syntax": ("Experiments/UpdateSyntax/UpdateSyntax.csproj", ("compiler",)),
    "updates": ("Experiments/UpdateChecks/UpdateChecks.csproj", ("compiler",)),
    "array-syntax": ("Experiments/ArraySyntax/ArraySyntax.csproj", ("compiler",)),
    "array-checks": ("Experiments/ArrayChecks/ArrayChecks.csproj", ("compiler",)),
    "collection-storage": ("Experiments/CollectionStorageChecks/CollectionStorageChecks.csproj", ("model",)),
    "linear-columns": ("Experiments/LinearColumnChecks/LinearColumnChecks.csproj", ("model", "compiler")),
    "types-bcl": ("Experiments/TypesBcl/TypesBcl.csproj", ("compiler", "map")),
    "ordered-helpers": ("Experiments/OrderedHelperChecks/OrderedHelperChecks.csproj", ("compiler",)),
    "http-bcl": ("Experiments/TypesBcl/Http/Http.csproj", ("compiler", "map")),
    "stream-transfers": ("Experiments/TypesBcl/Streams/Streams.csproj", ("compiler", "map")),
    "virtual-path-oracle": ("Experiments/IncursaCompatibility/Oracle.csproj", ()),
    "calendar-shift-oracle": ("Experiments/IncursaCompatibility/CalendarShift/CalendarOracle.csproj", ()),
    "pinned-billing": ("Experiments/IncursaCompatibility/Pinned/BillingCheck.csproj", ("compiler",)),
    "owned-columns": ("Experiments/OwnedColumnChecks/OwnedColumnChecks.csproj", ("model",)),
    "column-model": ("Experiments/ColumnModelChecks/ColumnModelChecks.csproj", ("model",)),
    "column-runtime": ("Experiments/ColumnRunnerChecks/ColumnRunnerChecks.csproj", ("map",)),
    "generic-operations": ("Experiments/GenericOperationChecks/GenericOperationChecks.csproj", ("compiler",)),
    "generic-foreach": ("Experiments/GenericForeachChecks/GenericForeachChecks.csproj", ("compiler",)),
    "generic-scope": ("Experiments/GenericScopeChecks/GenericScopeChecks.csproj", ("compiler",)),
    "generic-syntax": ("Experiments/GenericImportSyntax/GenericImportSyntax.csproj", ("compiler",)),
    "generic-import": ("Experiments/GenericImports/GenericImports.csproj", ("compiler",)),
    "generic-module": ("Experiments/GenericModuleChecks/GenericModuleChecks.csproj", ("compiler",)),
    "shared-examples": ("Experiments/SharedExamples/SharedExamples.csproj", ("compiler",)),
    "generic-examples": ("Experiments/GenericExamples/GenericExamples.csproj", ("compiler",)),
    "generic-records": ("Experiments/GenericRecordChecks/GenericRecordChecks.csproj", ("compiler",)),
    "pair-syntax": ("Experiments/GenericPairSyntax/GenericPairSyntax.csproj", ("compiler",)),
    "pair-open": ("Experiments/PairOpenChecks/PairOpenChecks.csproj", ("compiler",)),
    "pair-modules": ("Experiments/GenericPairModules/GenericPairModules.csproj", ("compiler",)),
    "translations": ("Experiments/TranslationChecks/TranslationChecks.csproj", ("compiler",)),
    "theoremsyntax": ("Experiments/TheoremSyntax/TheoremSyntax.csproj", ("compiler",)),
    "libraryproofs": ("Experiments/LibraryProofChecks/LibraryProofChecks.csproj", ("compiler",)),
    "specialization": ("Experiments/SpecializationChecks/SpecializationChecks.csproj", ("compiler",)),
    "dictionary-examples": ("Experiments/DictionaryExamples/DictionaryExamples.csproj", ("compiler",)),
    "generic-checks": ("Experiments/GenericChecks/GenericChecks.csproj", ("compiler",)),
    "safety": ("Experiments/SafetyChecks/SafetyChecks.csproj", ("compiler",)),
    "division-study": ("Experiments/TotalityCases/Analysis/DivisionStudy.csproj", ("map",)),
    "frozen-collections": ("Experiments/FrozenCollectionChecks/FrozenCollectionChecks.csproj", ("model", "compiler")),
    "frozen-table": ("Experiments/FrozenTableChecks/FrozenTableChecks.csproj", ("model", "compiler")),
    "frozenmodel": ("Experiments/FrozenModel/FrozenModel.csproj", ("map",)),
    "ownership": ("Experiments/FrozenOwnership/FrozenOwnership.csproj", ("model",)),
    "contracts": ("Experiments/FrozenContracts/FrozenContracts.csproj", ("ownership",)),
    "effects": ("Experiments/FrozenEffects/FrozenEffects.csproj", ("map", "contracts")),
    "entry-effects": ("Experiments/EffectChecks/EffectChecks.csproj", ("compiler",)),
    "retained-effects": ("Experiments/RetainedEffects/RetainedEffects.csproj", ("compiler",)),
    "scoped-effects": ("Experiments/ScopedEffects/ScopedEffects.csproj", ("compiler", "effects")),
    "pure-effects": ("Experiments/PureEffects/PureEffects.csproj", ("compiler", "effects")),
    "payment-effects": ("Experiments/PaymentEffects/PaymentEffects.csproj", ("compiler",)),
    "resources": ("Experiments/FrozenResources/FrozenResources.csproj", ()),
    "externalreads": ("Experiments/FrozenReads/FrozenReads.csproj", ("compiler", "model", "runtime", "codec")),
    "provider-context": ("Experiments/ContextBoundaryChecks/ContextBoundaryChecks.csproj", ("runtime",)),
    "sequence-trace": ("Experiments/SequenceTraceChecks/SequenceTraceChecks.csproj", ("library",)),
    "closed-provider": ("Experiments/ProviderContractChecks/ProviderContractChecks.csproj", ("library",)),
    "metal": ("Experiments/MetalHost/MetalHost.csproj", ("library",)),
    "numericwasm": ("Experiments/NumericWasmChecks/NumericWasmChecks.csproj", ("library",)),
    "pipeline": ("Experiments/PipelineChecks/PipelineChecks.csproj", ("map", "library", "recordbcl")),
}
BUILD_TOOLS = {"dedup": "_MonadTool", "logscan": "_Compiler"}
LIBRARIES = {"scopedmodel", "embedded", "model", "codec", "runtime", "compiler", "simulation", "map", "stream", "recordbcl",
             "handwritten", "fulfillment"}
OFFLINE = {"Experiments/OfflineKit/Session.cs", "Experiments/RecordRunner/UnixOutput.cs"}
LINKS = {"runtime": {"Experiments/RecordRunner/UnixOutput.cs"},
         "offline-tool": OFFLINE,
         "offline-player": OFFLINE, "offline-console": OFFLINE,
         "metal": {"Experiments/RecordRunner/UnixOutput.cs"},
         "http-debug": {"Experiments/Web/Loopback.cs", "Experiments/Library/ReplayFiles.cs"},
         "local-requests": {"Experiments/Library/ReplayFiles.cs", "Experiments/Library/ComponentValues.cs",
                            "Experiments/Library/ComponentCases.cs"},
         "compiler": {"Contracts.cs", "Frontend.cs", "Format.cs"},
         "externalreads": {"Experiments/MapExecution/ScalarRunner.cs", "Experiments/MapExecution/ScalarRunner.Blocks.cs",
                           "Experiments/MapExecution/ScalarRunner.Binding.cs",
                           "Experiments/MapExecution/ScalarRunner.Bytes.cs",
                           "Experiments/MapExecution/ScalarRunner.Concat.cs",
                           "Experiments/MapExecution/ScalarRunner.Delayed.cs",
                           "Experiments/MapExecution/ScalarRunner.Text.cs",
                           "Experiments/MapExecution/ScalarRunner.Loops.cs",
                           "Experiments/MapExecution/ScalarRunner.Pair.cs",
                           "Experiments/MapExecution/ScalarRunner.Prerequisite.cs",
                           "Experiments/MapExecution/ScalarRunner.Rebase.cs",
                           "Experiments/MapExecution/ScalarRunner.Sharing.cs",
                           "Experiments/MapExecution/ScalarTrace.cs", "Experiments/MapExecution/IterationCursor.cs",
                           "Experiments/MapExecution/CheckedWork.cs",
                           "Experiments/FrozenResources/FrozenStore.cs", "Experiments/FrozenResources/FrozenManifest.cs"},
         "pure-effects": {"Experiments/RetainedEffects/Advisory.cs"},
         "payment-effects": {"Experiments/RetainedEffects/Advisory.cs", "Experiments/ScopedEffects/Domain.cs"},
         "calendarcontrol": {"Experiments/RequestHost/EntryService.cs"},
         "pinned-billing": {"Experiments/IncursaCompatibility/CalendarShift/Oracle.cs"},
         "tasks": {"Experiments/PlanRunner/Interpreter.cs"}}
SIMULATION = {"Simulation/Simulator.cs", "Simulation/Verifier.cs", "Simulation/Reference.cs"}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


KERNEL_HOSTS = {"numeric", "domainmeasure", "web"}


def evaluate(name, *settings):
    cmd = ["dotnet", "msbuild", PROJECTS[name][0], "-nologo", "-m:2", "-p:Configuration=Release",
           "-getProperty:OutputType,TargetFramework",
           "-getItem:ProjectReference,Reference,PackageReference,FrameworkReference,Compile", *settings]
    return json.loads(subprocess.check_output(cmd, cwd=ROOT, timeout=60))


def relative(item):
    path = Path(item["FullPath"]).resolve()
    return path.relative_to(ROOT).as_posix() if path.is_relative_to(ROOT) else str(path)


def check(name, data, scheduled=False, compiled=False):
    project, refs = PROJECTS[name]
    props, items = data["Properties"], data["Items"]
    output = "Library" if name in LIBRARIES else "Exe"
    require(props["OutputType"] == output and props["TargetFramework"] == "net10.0", "output or framework")
    if compiled:
        require(name in KERNEL_HOSTS and [r["Identity"] for r in items["Reference"]] == ["GiveNumeric"],
                "compiled host may only reference its kernel")
        require(not any(relative(c).endswith("/Checked.cs") for c in items["Compile"]), "checked host in deployment")
        refs = ()
    for kind in (("PackageReference",) if compiled else ("Reference", "PackageReference")):
        require(not items[kind], f"unexpected {kind}: {[r['Identity'] for r in items[kind]]}")
    frameworks = ["Microsoft.NETCore.App"]
    if name in {"web", "http-debug"}:
        frameworks.append("Microsoft.AspNetCore.App")
    require(sorted(i["Identity"] for i in items["FrameworkReference"]) == sorted(frameworks), "shared framework")
    actual = []
    for ref in items["ProjectReference"]:
        target = relative(ref)
        if name in BUILD_TOOLS and target == PROJECTS["library"][0]:
            require(all(ref.get(k) == v for k, v in dict(ReferenceOutputAssembly="false", Private="false",
                        PrivateAssets="all", OutputItemType=BUILD_TOOLS[name]).items()), "compiler must be build-only")
        else:
            require(ref.get("ReferenceOutputAssembly", "true").lower() == "true", "unexpected build-only tool")
        actual.append(target)
    required = [PROJECTS[key][0] for key in refs]
    if name in BUILD_TOOLS:
        required.append(PROJECTS["library"][0])
    if scheduled:
        required.append(PROJECTS["scheduler"][0])
    require(sorted(actual) == sorted(required), f"project references {actual}, expected {required}")

    links = LINKS.get(name, set())
    sources = [relative(item) for item in items["Compile"]]
    require(len(sources) == len(set(sources)), "duplicate compiled source")
    if name == "offline-tool":
        require(not any("/NativeC/" in src for src in sources), "retired C backend in the compiler")
    require(links <= set(sources), f"missing links {links - set(sources)}")
    if name == "web" and compiled:
        host = {"Experiments/Web/" + f for f in ("Loopback.cs", "GiveEndpoint.cs", "GiveHttp.cs")}
        require(set(sources) == host, "unexpected HTTP deployment sources")
    if name == "simulation":
        require(SIMULATION <= set(sources), "missing Flow execution source")
    for src in sources:
        path = Path(src)
        if name == "cli":
            local = (path.parent == Path(".") or path.parts[0] in {"CompilerTests", "Generated"})
            local = local and src not in LINKS["compiler"] and "Simulation/" + src not in SIMULATION
        else:
            local = path.is_relative_to(Path(project).parent)
        require(local or src in links, f"foreign source {src}")


def controls(results, compiled):
    # Edit evaluated data in memory. A rejection must come from the targeted rule.
    cases = [
        ("offline-console", "ProjectReference", "compiler", "project references"),
        ("offline-player", "ProjectReference", "compiler", "project references"),
        ("offline-player", "Compile", "Experiments/OfflineKit/Tool/Cases.cs", "foreign source"),
        ("languagelab", "ProjectReference", "map", "project references"),
        ("map", "ProjectReference", "compiler", "project references"),
        ("map", "ProjectReference", "fulfillment", "project references"),
        ("suspension", "ProjectReference", "compiler", "project references"),
        ("suspension", "ProjectReference", "fulfillment", "project references"),
        ("fulfillment", "ProjectReference", "compiler", "project references"),
        ("fulfillment-checks", "ProjectReference", "local-requests", "project references"),
        ("editor", "ProjectReference", "fulfillment", "project references"),
        ("editor", "ProjectReference", "http-debug", "project references"),
        ("map", "ProjectReference", "http-debug", "project references"),
        ("http-debug", "ProjectReference", "library", "project references"),
        ("http-debug", "ProjectReference", "local-requests", "project references"),
        ("compiler", "ProjectReference", "languagelab", "project references"),
        ("compiler", "ProjectReference", "scopedstudy", "project references"),
        ("scopedmodel", "ProjectReference", "compiler", "project references"),
        ("compiler", "ProjectReference", "effects", "project references"),
        ("map", "ProjectReference", "externalreads", "project references"),
        ("externalreads", "Compile", "Experiments/MapExecution/ScalarRunner.Unlisted.cs", "foreign source"),
        ("model", "ProjectReference", "resources", "project references"),
        ("resources", "ProjectReference", "compiler", "project references"),
        ("scopedmodel", "ProjectReference", "runtime", "project references"),
        ("scopedmodel", "ProjectReference", "map", "project references"),
        ("model", "ProjectReference", "scopedmodel", "project references"),
        ("model", "ProjectReference", "strings", "project references"),
        ("scalar-activation", "ProjectReference", "library", "project references"),
        ("strings", "ProjectReference", "codec", "project references"),
        ("incremental", "ProjectReference", "compiler", "project references"),
        ("recordbcl", "ProjectReference", "runtime", "project references"),
        ("records", "ProjectReference", "compiler", "project references"),
        ("projectprobe", "ProjectReference", "library", "project references"),
        ("numeric", "ProjectReference", "compiler", "project references"),
        ("web", "ProjectReference", "compiler", "project references"),
        ("web-deployment", "ProjectReference", "apps", "project references"),
        ("web-deployment", "Reference", "Monad.Compiler", "compiled host may only reference its kernel"),
        ("web-deployment", "Compile", "Experiments/Web/Program.cs", "unexpected HTTP deployment sources"),
        ("domainmeasure", "ProjectReference", "compiler", "project references"),
        ("handwritten", "ProjectReference", "map", "project references"),
        ("calendarcontrol", "ProjectReference", "compiler", "project references"),
        ("demand", "ProjectReference", "compiler", "project references"),
        ("runtime", "ProjectReference", "compiler", "project references"),
        ("model", "ProjectReference", "runtime", "project references"),
        ("codec", "ProjectReference", "compiler", "project references"),
        ("platform", "ProjectReference", "library", "project references"),
        ("request", "ProjectReference", "compiler", "project references"),
        ("codec", "ProjectReference", "map", "project references"),
        ("modeltool", "ProjectReference", "compiler", "project references"),
        ("modeltool", "ProjectReference", "map", "project references"),
        ("modelchecks", "ProjectReference", "compiler", "project references"),
        ("simulation", "ProjectReference", "cli", "project references"),
        ("compiler", "ProjectReference", "embedded", "project references"),
        ("embedded", "ProjectReference", "model", "project references"),
        ("embedded", "ProjectReference", "editor", "project references"),
        ("editor", "ProjectReference", "cli", "project references"),
        ("apps", "ProjectReference", "editor", "project references"),
        ("pinned-billing", "Compile", "Experiments/IncursaCompatibility/CalendarShift/Cases.cs", "foreign source"),
        ("compiler", "Compile", "Benchmarks/Dedup/Program.cs", "foreign source"),
        ("cli", "Compile", "Simulation/Simulator.cs", "foreign source"),
        ("runtime", "Reference", "Monad.Compiler", "unexpected Reference"),
        ("dedup", "tool", "", "compiler must be build-only"),
        ("logscan", "tool", "", "compiler must be build-only"),
        ("logscan", "ProjectReference", "map", "project references"),
    ]
    for name, kind, value, reason in cases:
        deployment = name == "web-deployment"
        if deployment:
            name = "web"
        mutated = copy.deepcopy((compiled if deployment else results)[name])
        items = mutated["Items"]
        if kind == "tool":
            tool = next(ref for ref in items["ProjectReference"] if relative(ref) == PROJECTS["library"][0])
            tool["ReferenceOutputAssembly"] = "true"
        elif kind == "Reference":
            items[kind].append({"Identity": value})
        else:
            path = PROJECTS[value][0] if kind == "ProjectReference" else value
            items[kind].append({"FullPath": str(ROOT / path)})
        try:
            check(name, mutated, compiled=deployment)
        except ValueError as error:
            require(str(error).startswith(reason), f"unexpected failure: {error}")
        else:
            raise ValueError(f"accepted invalid {name} {kind} {value}")
    return len(cases)


def main():
    results, compiled = {}, {}
    for name, (path, _) in PROJECTS.items():
        try:
            results[name] = evaluate(name)
            check(name, results[name])
            if name in KERNEL_HOSTS:
                compiled[name] = evaluate(name, "-p:KernelDir=standalone")
                check(name, compiled[name], compiled=True)
            if name == "tasks":
                check(name, evaluate(name, "-p:WithScheduler=true"), scheduled=True)
        except (ValueError, subprocess.SubprocessError) as error:
            sys.exit(f"{path}: {error}")
    print(f"PASS {len(results)} projects, TaskBench scheduler toggle, {controls(results, compiled)} negative controls")


if __name__ == "__main__":
    main()
