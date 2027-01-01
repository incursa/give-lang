// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monad.Compiler;
using Monad.Computation;

namespace Monad.Library;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<TextKind>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<ClrEffect>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<Cil.Body>(JsonNamingPolicy.KebabCaseLower) },
        WriteIndented = true
    };

    private sealed record Issue(string Code, string Message, LibraryLocation? Location);

    // Pins include a single LF on every host when it fits the reader budget.
    internal static void WriteDocument(string json, int limit)
    {
        Console.Write(json);
        if (Encoding.UTF8.GetByteCount(json) < limit) Console.Write('\n');
    }

    internal static string ScalarDocument(ScalarPlan plan) => ReplayFiles.ScalarDocument(plan);

    // A saved model and an in-memory compilation must agree on the exact
    // document, including the trailing newline when the reader has room.
    internal static byte[] PlanBytes(GiveAnalysis result)
    {
        if (result.Transform is { } transform) return transform.Write();
        if (result.Entries is { } entries)
        {
            var bytes = entries.Write();
            return bytes.Length < EntryPackage.MaxBytes ? [.. bytes, (byte)'\n'] : bytes;
        }
        if (result.Scalar is { } scalar) return Encoding.UTF8.GetBytes(ScalarDocument(scalar));
        string json = result.Pipeline?.Write() ?? result.Segments?.Write() ??
            throw new InvalidDataException("No executable Give plan.");
        return Encoding.UTF8.GetBytes(json + '\n');
    }

    internal static void WritePlan(GiveAnalysis result) => Console.OpenStandardOutput().Write(PlanBytes(result));

    private static async Task<int> Main(string[] args)
    {
        bool json = args is ["check", _, "--json"];
        try
        {
            if (args is ["component", var componentAction, .. var componentArgs])
                return ComponentCommand.Run(componentAction, componentArgs);
            if (args is ["console-plan" or "console-check", .. var consoleArgs])
                return ConsoleCommands.Build(consoleArgs, args[0] == "console-check");
            if (args is ["http-plan", "--source", var webLibrary, var webCaller])
                return ModuleCommands.HttpPlan(webLibrary, null, webCaller);
            if (args is ["http-plan", "--module", var webModule, var webPin, var httpCaller])
                return ModuleCommands.HttpPlan(webModule, webPin, httpCaller);
            if (args is ["run-columns", .. var columnArguments])
                return ColumnProgram.Run(columnArguments);
            if (args is ["explain-binding", .. var bindingArgs])
                return BindingCommand.Run(bindingArgs);
            if (args is ["linked-source-trace", var liveLibrary, var liveCaller, var liveInput])
                return LinkedTraceCommand.Run(liveLibrary, null, liveCaller, liveInput);
            if (args is ["linked-trace", var moduleFile, var modulePin, var callerFile, var traceInput])
                return LinkedTraceCommand.Run(moduleFile, modulePin, callerFile, traceInput);
            if (args is ["project-observed", var observed]) return ApplicationCommand.Run(observed);
            if (args is ["project-build-trace", "--source", var helperSource, var projectSource])
                return BuildTraceCommand.Linked(helperSource, null, projectSource);
            if (args is ["project-build-trace", "--module", var helperModule, var helperPin, var traceCaller])
                return BuildTraceCommand.Linked(helperModule, helperPin, traceCaller);
            if (args is ["project-build-trace", var buildTraceFile]) return BuildTraceCommand.Run(buildTraceFile);
            if (args is ["freeze" or "frozen" or "build-frozen" or "explain-frozen", ..]) return FrozenCommands.Run(args);
            if (args is ["explain-safety", ..]) return SafetyCommands.Run(args);
            bool replay = args is ["project-plan" or "project-trace" or "project-bundle-schema", "--rebuild-original", ..];
            if (replay) args = [args[0], .. args[2..]];
            string? archiveBinding = null;
            if (!replay && args is ["project-plan" or "project-trace" or "project-bundle-schema",
                "--rebuild-pinned", var archiveSchema, _, ..])
            {
                archiveBinding = archiveSchema;
                args = [args[0], .. args[3..]];
            }
            GiveProject Project(string path)
            {
                var snapshot = GiveProject.Load(path);
                return archiveBinding == null ? snapshot : snapshot.ForBundleReplay(archiveBinding);
            }
            GiveTextMode textMode = GiveTextMode.Inline;
            if (args is ["project-plan" or "project-trace" or "project-check" or "package" or "compose" or "link",
                "--legacy-text", _, ..])
            {
                textMode = GiveTextMode.LegacyExpansion;
                args = [args[0], .. args[2..]];
            }
            if (args is ["project-check", "--package", .. var sources])
                return PackageCommands.Build(sources, textMode, checkOnly: true);
            if (args is ["project-check", "--pack" or "--link", .. var inputs])
                return ModuleCommands.Run([args[1][2..], .. inputs], textMode, checkOnly: true);
            if (args is ["proofs", .. var evidence]) return ProofCommands.Write(evidence);
            if (args is ["package", .. var files]) return PackageCommands.Build(files, textMode);
            if (args is ["inspect-effects", ..]) return EffectCommands.Run(args);
            if (args is ["inspect-route", var package, var entry]) return PackageCommands.Inspect(package, entry);
            if (args is ["compose", var application]) return ApplicationCommands.Compose(application, textMode);
            if (args is ["pack" or "link", ..]) return ModuleCommands.Run(args, textMode);
            // Old bundles parsed an explicit int after foreach as inferred.
            // Return only the equivalent source for replay, never a plan or permission
            // to compile an invalid annotation on the normal project path.
            if (args is ["project-legacy-loop-source", var legacyFile])
            {
                var tree = GiveProject.Load(legacyFile).Tree;
                var text = new StringBuilder(tree.SourceText.Text);
                foreach (var node in tree.Root.DescendantNodes())
                {
                    var token = node switch
                    {
                        LoopSyntax { Keyword.Text: "foreach" } loop => loop.DeclaredType,
                        RepeatSyntax { Keyword.Text: "foreach" } loop => loop.DeclaredType,
                        _ => null
                    };
                    if (token?.Text == "int")
                        text.Replace("int", "var", token.Span.Start, token.Span.Length);
                }
                Console.OpenStandardOutput().Write(Encoding.UTF8.GetBytes(text.ToString()));
                return 0;
            }
            string? feature = null;
            if (args is ["project-bundle-schema", "--tail-call-source" or "--private-collection-source" or "--cursor-source" or "--union-source" or "--counted-start-source" or "--generic-statements-source" or "--nested-field-source" or "--inference-source" or "--collection-source" or "--projection-source" or "--record-transform-source" or "--list-source" or "--expression-source" or "--typed-local-source" or "--predicate-source" or "--update-source" or "--record-state-source" or "--pair-source" or "--array-source" or "--no-array-source", var bundleInput])
            {
                feature = args[1];
                args = [args[0], bundleInput];
            }
            if (args is ["project-bundle-schema", var source])
            {
                // An uncalled helper containing a literal may also need v2
                // to rebuild even when its body is absent from the final plan.
                var tree = Project(source).Tree;
                // Reject a relabeled source before evaluating closed initializers.
                // Check the most recent syntax first, even in dormant helpers.
                if (tree.Root.UsesFieldEquality)
                    throw new InvalidDataException("GV2131: Use a scoped module for field equality. Source bundles cannot carry this declaration.");
                bool tailCalls = tree.Root.UsesBoundedTailCalls;
                if (tailCalls && (replay || feature is not (null or "--tail-call-source")))
                    throw new InvalidDataException("Bounded tail calls require give.bundle.v39.");
                if (feature == "--tail-call-source")
                {
                    if (!tailCalls) throw new InvalidDataException("Expected a bounded tail call for give.bundle.v39.");
                    feature = null;
                }
                bool privateCollections = DataCompiler.UsesPrivateCollections(tree.Root);
                if (privateCollections && (replay || feature is not (null or "--private-collection-source")))
                    throw new InvalidDataException("Private collection fields in arrays require give.bundle.v38.");
                if (feature == "--private-collection-source")
                {
                    if (!privateCollections) throw new InvalidDataException("Expected private collection fields in arrays for give.bundle.v38.");
                    feature = null;
                }
                bool cursors = tree.Root.UsesCursorLoops;
                if (cursors && (replay || feature is not (null or "--cursor-source")))
                    throw new InvalidDataException("Cursor loops require give.bundle.v37.");
                if (feature == "--cursor-source")
                {
                    if (!cursors) throw new InvalidDataException("Expected a cursor loop for give.bundle.v37.");
                    feature = null;
                }
                bool unions = tree.Root.UsesUnions;
                if (unions && (replay || feature is not (null or "--union-source")))
                    throw new InvalidDataException("Closed unions require give.bundle.v36.");
                if (feature == "--union-source")
                {
                    if (!unions) throw new InvalidDataException("Expected closed union syntax for give.bundle.v36.");
                    feature = null;
                }
                bool countedStart = tree.Root.UsesCountedStart;
                if (countedStart && (replay || feature is not (null or "--counted-start-source")))
                    throw new InvalidDataException("Explicit loop starts require give.bundle.v35.");
                if (feature == "--counted-start-source")
                {
                    if (!countedStart) throw new InvalidDataException("Expected an explicit loop start for give.bundle.v35.");
                    feature = null;
                }
                bool genericStatements = tree.Root.UsesGenericStatements;
                if (genericStatements && (replay || feature is not (null or "--generic-statements-source")))
                    throw new InvalidDataException("Generic statements require give.bundle.v34.");
                if (feature == "--generic-statements-source")
                {
                    if (!genericStatements) throw new InvalidDataException("Expected a generic statement body for give.bundle.v34.");
                    feature = null;
                }
                bool nested = tree.Root.RequiresRecordSyntax;
                if (nested && (replay || feature is not (null or "--nested-field-source")))
                    throw new InvalidDataException("Constructed record fields and fixed type arguments require give.bundle.v33.");
                if (feature == "--nested-field-source")
                {
                    if (!nested) throw new InvalidDataException("Expected a constructed record field or a fixed type argument for give.bundle.v33.");
                    feature = null;
                }
                bool inferred = DataCompiler.UsesInferredCalls(tree.Root);
                if (inferred && (replay || feature is not (null or "--inference-source")))
                    throw new InvalidDataException("Inferred generic calls require give.bundle.v32.");
                if (feature == "--inference-source")
                {
                    if (!inferred) throw new InvalidDataException("Expected an inferred generic call for give.bundle.v32.");
                    feature = null;
                }
                bool collections = tree.Root.UsesExtendedCollections;
                if (collections && (replay || feature is not (null or "--collection-source")))
                    throw new InvalidDataException("Guarded generic foreach, integer index arithmetic, fixed int or bool storage and private unary fields require give.bundle.v31.");
                if (feature == "--collection-source")
                {
                    if (!collections) throw new InvalidDataException("Expected guarded generic foreach, integer index arithmetic, fixed int or bool storage or private unary fields for give.bundle.v31.");
                    feature = null;
                }
                bool projection = tree.Root.UsesForeachProjection;
                if (projection && (replay || feature is not (null or "--projection-source")))
                    throw new InvalidDataException("Projected generic foreach requires give.bundle.v30.");
                if (feature == "--projection-source")
                {
                    if (!projection) throw new InvalidDataException("Expected projected generic foreach for give.bundle.v30.");
                    feature = null;
                }
                // In earlier versions a retained record boundary takes precedence.
                bool expectRecord = feature == "--record-transform-source";
                bool olderBundle = feature != null && !expectRecord;
                if (expectRecord) feature = null;
                bool lists = tree.Root.UsesTrailingCommaOrGenericForeach;
                if (lists && (replay || feature is not (null or "--list-source")))
                    throw new InvalidDataException("Trailing commas and generic foreach require give.bundle.v28.");
                if (feature == "--list-source")
                {
                    if (!lists) throw new InvalidDataException("Expected a trailing comma or generic foreach for give.bundle.v28.");
                    feature = null;
                }
                bool statements = tree.Root.UsesExtendedStatements;
                bool expressionSource = feature == "--expression-source";
                if (statements && (replay || feature != null && !expressionSource))
                    throw new InvalidDataException("Compound updates, unbraced returns, generic guard clauses and char loop headers require give.bundle.v27.");
                // Text joins, ranges and foreach need resolved operand types. Check
                // the earlier features normally, then verify the exact tag.
                if (expressionSource) feature = null;
                bool locals = tree.Root.UsesTypedLocals;
                if (locals && (replay || feature is not (null or "--typed-local-source")))
                    throw new InvalidDataException("Typed locals require give.bundle.v26 and current lowering.");
                if (!locals && feature == "--typed-local-source")
                    throw new InvalidDataException("Expected typed locals for give.bundle.v26.");
                bool predicates = !tree.Root.Theorems.IsEmpty || tree.Root.UsesPredicates;
                if (!locals && predicates && (replay || feature is not (null or "--predicate-source")))
                    throw new InvalidDataException("Theorems and predicates require give.bundle.v25 and current lowering.");
                if (!predicates && feature == "--predicate-source")
                    throw new InvalidDataException("Expected theorems or predicate source for give.bundle.v25.");
                bool updates = tree.Root.UsesUpdates;
                if (!locals && !predicates && updates && (replay || feature is not (null or "--update-source")))
                    throw new InvalidDataException("Writable arguments require give.bundle.v24 and current lowering.");
                if (!updates && feature == "--update-source")
                    throw new InvalidDataException("Expected writable arguments for give.bundle.v24.");
                bool pairs = tree.Root.UsesGenericPairs;
                bool arrays = tree.Root.UsesArrays;
                if (!locals && pairs && (replay || feature is not (null or "--pair-source" or "--record-state-source" or "--update-source" or "--predicate-source")))
                    throw new InvalidDataException("Two-parameter templates require give.bundle.v22 and current lowering.");
                if (!pairs && feature == "--pair-source")
                    throw new InvalidDataException("Expected two-parameter templates for give.bundle.v22.");
                if (arrays && (replay || feature == "--no-array-source"))
                    throw new InvalidDataException("Array storage requires give.bundle.v21 and current lowering.");
                if (!arrays && feature == "--array-source")
                    throw new InvalidDataException("Expected array source for give.bundle.v21.");
                var binding = DataCompiler.BindGive(tree, textMode, replay);
                if (!binding.Diagnostics.IsEmpty) throw new InvalidDataException("Cannot bundle invalid Give source.");
                bool expressions = statements || binding.HasExtendedBinding;
                if (expressionSource && !expressions)
                    throw new InvalidDataException("Expected compound updates, unbraced returns, generic guard clauses, char loop headers, array iteration, independent record array lengths, record Require, text ranges or text + int for give.bundle.v27.");
                if (expressions && (replay || feature != null))
                    throw new InvalidDataException("This source requires give.bundle.v27 and current lowering.");
                // Whether a writable loop local is an ordinary record depends on
                // its checked layout, including when the loop itself is dormant.
                if (!locals && binding.UsesRecordState && (replay || feature is not (null or "--record-state-source" or "--update-source" or "--predicate-source")))
                    throw new InvalidDataException("Record loop state requires give.bundle.v23 and current lowering.");
                if (!binding.UsesRecordState && feature == "--record-state-source")
                    throw new InvalidDataException("Expected record loop state for give.bundle.v23.");
                // Attempt, Optional and Recover already have scalar encodings.
                // Only the new retained execution boundary needs another reader.
                var plan = binding.Plan();
                bool recovery = plan.Entries?.UsesRecovery == true || plan.Transform?.Package.UsesRecovery == true;
                bool recordTransform = plan.Transform?.Version == TransformPlan.RecordSchema;
                if (expectRecord && !recordTransform)
                    throw new InvalidDataException("Expected a record transform for give.bundle.v29.");
                if (recordTransform && (replay || olderBundle))
                    throw new InvalidDataException("Record transforms require give.bundle.v29 and current lowering.");
                Console.WriteLine(tailCalls ? "give.bundle.v39" : privateCollections ? "give.bundle.v38" : cursors ? "give.bundle.v37" : unions ? "give.bundle.v36" : countedStart ? "give.bundle.v35" : genericStatements ? "give.bundle.v34" : nested ? "give.bundle.v33" : inferred ? "give.bundle.v32" : collections ? "give.bundle.v31" : projection ? "give.bundle.v30" : recordTransform ? "give.bundle.v29" :
                    lists ? "give.bundle.v28" : expressions ? "give.bundle.v27" : locals ? "give.bundle.v26" : predicates ? "give.bundle.v25" : updates ? "give.bundle.v24" :
                    binding.UsesRecordState ? "give.bundle.v23" :
                    pairs ? "give.bundle.v22" : arrays ? "give.bundle.v21" :
                    tree.Root.UsesClosedGenerics ? "give.bundle.v20" :
                    binding.UsesLineConstants ? "give.bundle.v19" :
                    binding.UsesBuildEvaluation ? "give.bundle.v18" :
                    binding.UsesBytesOrCharConcat ? "give.bundle.v17" :
                    recovery ? "give.bundle.v16" :
                    binding.UsesCharacters ? "give.bundle.v15" :
                    binding.UsesRecordReturns ? "give.bundle.v14" :
                    binding.UsesPrimitives ? "give.bundle.v13" :
                    binding.UsesContextualNames ? "give.bundle.v12" :
                    tree.Root.DescendantNodes().Any(n => n is TypeTestExpressionSyntax) ? "give.bundle.v11" :
                    binding.UsesProjectedCaptures ? "give.bundle.v10" :
                    tree.Root.Types.Any(t => t.Members.Any(m => m.OperatorToken != null)) ? "give.bundle.v9" :
                    tree.Root.DescendantNodes().Any(n => n is LambdaSyntax) ? "give.bundle.v8" :
                    binding.UsesBlocks ? "give.bundle.v7" :
                    tree.Root.DescendantNodes().Any(n => n is LoopSyntax) ? "give.bundle.v5" :
                    tree.Tokens.Any(t => t.Kind == TokenKind.OpenBracket) ||
                    binding.UsesEntryViews ? "give.bundle.v4" :
                    tree.Tokens.Any(t => t.Kind == TokenKind.TemplateStart) ? "give.bundle.v3" :
                    binding.UsesInlineText ? "give.bundle.v2" : "give.bundle.v1");
                return 0;
            }
            var limits = new GiveConstantLimits();
            bool specified = false;
            if (args is ["project-plan" or "project-check" or "project-analyze", ..])
                limits = PackageCommands.TakeLimits(ref args, out specified);
            if (args is ["project-plan" or "project-check" or "project-analyze" or "project-trace" or "project-inspect", var projectFile])
            {
                var snapshot = args[0] == "project-check" ? GiveProject.LoadForCheck(projectFile) : Project(projectFile);
                if (specified && snapshot.Profile != "give")
                    throw new InvalidDataException("Build-time constant limits apply only to Give v3 projects.");
                if (args[0] == "project-check" && snapshot.Profile == "give")
                {
                    if (textMode == GiveTextMode.Inline && !snapshot.Tree.Root.Theorems.IsEmpty &&
                        snapshot.Tree.Root.Functions.All(f => f.TypeParameter != null) &&
                        snapshot.Tree.Root.Types.All(t => t.TypeParameter != null))
                    {
                        var proofPackage = new GivePackage([snapshot.Tree.SourceText], budget: new() { Constants = limits });
                        var checkedProof = proofPackage.Theorems!;
                        Console.WriteLine($"PASS Give proofs with {checkedProof.Model.Theorems.Length} exported or required declarations");
                        return 0;
                    }
                    var binding = textMode == GiveTextMode.Inline && DataCompiler.IsCollectionSource(snapshot.Tree)
                        ? DataCompiler.FreezeCollections(snapshot.Tree, Stream.Null, limits).Binding
                        : textMode == GiveTextMode.Inline && DataCompiler.IsFrozenSource(snapshot.Tree)
                        ? DataCompiler.FreezeGive(snapshot.Tree, Stream.Null, limits).Binding
                        : DataCompiler.BindGive(snapshot.Tree, textMode, false, limits);
                    foreach (var issue in binding.Diagnostics)
                        Console.Error.WriteLine(snapshot.Tree.SourceText.Format(issue));
                    if (!binding.Diagnostics.IsEmpty) return 1;
                    Console.WriteLine("PASS Give types");
                    return 0;
                }
                if (replay && snapshot.Profile != "give")
                    throw new InvalidDataException("Original slot layout applies only to Give v3 projects.");
                var result = snapshot.Profile == "give"
                    ? DataCompiler.BindGive(snapshot.Tree, textMode, replay, limits).Plan()
                    : snapshot.Analyze(textMode);
                foreach (var issue in result.Diagnostics)
                    Console.Error.WriteLine(snapshot.Tree.SourceText.Format(issue));
                if (!result.Diagnostics.IsEmpty) return 1;
                if ((result.Entries ?? result.Transform?.Package) is { } app)
                {
                    if (args[0] is "project-analyze" or "project-inspect")
                        return PackageCommands.Inspect(app, app.Exports.Single(), result.Transform);
                    if (args[0] == "project-trace")
                        throw new InvalidDataException((result.Transform != null ? "Retained" : "Console") +
                            " replay is unavailable. Use give inspect SOURCE.gv for static order.");
                }
                if (args[0] is "project-trace" or "project-inspect")
                {
                    var plan = result.Scalar ?? throw new InvalidDataException("Replay requires a scalar Give plan.");
                    var locations = result.Locations.ToDictionary(p => p.Key, p => p.Value.Select(span =>
                    {
                        var (line, column) = snapshot.Tree.SourceText.GetLinePosition(span.Start);
                        return new { line = line + 1, column = column + 1 };
                    }));
                    Console.WriteLine(JsonSerializer.Serialize(new { plan = JsonElement.Parse(plan.Write()), locations }));
                }
                else if (args[0] == "project-analyze")
                    Console.WriteLine(JsonSerializer.Serialize(result.Scalar?.Proof ??
                        throw new InvalidDataException("Analysis requires a scalar Give plan."), Json));
                else if (args[0] == "project-plan") WritePlan(result);
                else Console.WriteLine($"PASS {snapshot.Profile}");
                return 0;
            }
            if (args is ["test"])
            {
                CilTests.Test();
                PrefixTests.Test();
                MapTests.Test();
                await AsyncTests.Test();
                DocumentationTests.Test();
                Console.WriteLine("PASS library CIL, async callbacks and XML documentation");
                return 0;
            }
            if (args is ["build-batch", _, _])
            {
                Cil.BuildBatch(args[1], args[2]);
                return 0;
            }
            if (args is ["build-arrays", _, _] or ["build-arrays", _, _, "--cpu-catalog", _])
            {
                Cil.BuildArrays(args[1], args[2], args.Length == 5 ? args[4] : null);
                return 0;
            }
            if (args is ["build-pipeline" or "build-plan", ..])
                throw new InvalidDataException($"Choose an explicit target. Use {ModelCompiler.Usage}. Select cil,wasm for both numeric images.");
            if (args is ["compile-plan", ..])
            {
                if (args is not [_, "--target", var target, var planFile, var destination] || !ModelCompiler.IsTarget(target))
                    throw new InvalidDataException(ModelCompiler.Usage);
                ModelCompiler.Write(target, ModelCompiler.Read(planFile), destination);
                Console.WriteLine($"Built {target} in {destination}.");
                return 0;
            }
            if (args is ["explain-plan", var inspection])
            {
                Console.WriteLine(ModelCompiler.Explain(ModelCompiler.Read(inspection)));
                return 0;
            }
            if (args is ["build-search" or "build-map" or "build-record" or "build-writer", _, _])
            {
                string command = args[0];
                using var input = File.OpenRead(args[1]);
                if (input.Length > (command is "build-record" or "build-writer" ? ScalarPlan.MaxBytes : 1 << 20))
                    throw new InvalidDataException("Oversize plan document.");
                byte[] bytes = new byte[input.Length];
                input.ReadExactly(bytes);
                if (command == "build-writer")
                {
                    var plan = ScalarPlan.Read(bytes);
                    byte[] writer = Cil.EmitWriter(plan);
                    var manifest = NumericTarget.Payload(plan) is { } payload ? JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        schema = NumericTarget.PayloadWriterVersion, assembly = "GiveWriter", type = "Give.Generated.Writer",
                        method = "Run", valueNamespace = "Give.Generated.WriterValues", input = plan.Input,
                        output = plan.Output, payloadField = payload.Name, maxBytes = Monad.Runtime.Library.MaxUnits,
                        maxGeneratedBytes = NumericTarget.MaxWriterBytes, overlap = NumericTarget.Overlap,
                        insufficientCapacity = NumericTarget.ShortDestination,
                        planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(writer)
                    }) : JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        schema = NumericTarget.WriterVersion, assembly = "GiveWriter", type = "Give.Generated.Writer",
                        method = "Run", valueNamespace = "Give.Generated.WriterValues", input = plan.Input,
                        output = plan.Output, maxBytes = NumericTarget.MaxWriterBytes,
                        insufficientCapacity = NumericTarget.ShortDestination,
                        planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(writer)
                    });
                    Publish(args[2], "GiveWriter", writer, null, manifest, null);
                    Console.WriteLine("Built GiveWriter.dll");
                    return 0;
                }
                if (command == "build-record")
                {
                    var plan = ScalarPlan.Read(bytes);
                    byte[] recordImage = Cil.EmitRecord(plan);
                    var manifest = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        schema = NumericTarget.RecordVersion(plan), assembly = "GiveRecords", type = "Give.Generated.Records",
                        method = "Run", valueNamespace = "Give.Generated.Values", input = plan.Input,
                        output = plan.Output, planSha256 = ReplayFiles.Hash(bytes), assemblySha256 = ReplayFiles.Hash(recordImage)
                    });
                    Publish(args[2], "GiveRecords", recordImage, null, manifest, null);
                    Console.WriteLine("Built GiveRecords.dll");
                    return 0;
                }
                var (name, dll) = command == "build-map"
                    ? ("IntegerMap", Cil.EmitMap(MapPlan.Read(bytes)))
                    : ("PrefixSearch", Cil.EmitSearch(PrefixSearchPlan.Read(bytes)));
                var library = File.ReadAllBytes(typeof(Monad.Runtime.Library).Assembly.Location);
                var description = ModelCompiler.DescribeLibrary(name, bytes, dll, library);
                Publish(args[2], name, dll, library, description, null);
                Console.WriteLine($"Built {name}.dll");
                return 0;
            }
            string? stream = args switch
            {
                ["build", _, _, "--stream", var name] => name,
                ["inspect", _, "--stream", var name] => name,
                _ => null
            };
            if (stream == null && !json && args is not (["check", _] or ["build", _, _] or ["plan", _] or ["inspect", _] or ["search-plan", _, _, _] or ["map-plan" or "pipeline-plan", _, _]))
                throw new ArgumentException("Expected project-check FILE.gv.json, project-plan FILE.gv.json, check PROJECT [--json], plan PROJECT, inspect PROJECT [--stream EXPORT], build PROJECT DIR [--stream EXPORT], search-plan PROJECT PAIR DECIDE, build-search PLAN DIR, map-plan PROJECT ITEM, build-map PLAN DIR, pipeline-plan PROJECT RECIPE, compile-plan --target cil|wasm|cil,wasm PLAN DIR, build-record PLAN DIR, build-batch PACKAGE DIR, build-arrays PACKAGE DIR [--cpu-catalog FILE], build-writer PLAN DIR or test.");

            var project = LibraryProject.Load(args[1]);
            if (!project.Diagnostics.IsEmpty) return Report(project.Diagnostics);
            var analysis = DataCompiler.AnalyzeLibrary(project.Tree, project.Exports, project.ClrImports);
            if (!analysis.Diagnostics.IsEmpty) return Report(analysis.Diagnostics);
            foreach (var function in analysis.Functions) DataVerifier.VerifyLibrary(function);
            if (args[0] == "check") return Report([]);

            if (args[0] is "search-plan" or "map-plan" or "pipeline-plan")
            {
                Plan Role(string name) => LibraryPlanning.Create(analysis.Functions.SingleOrDefault(f => f.Name == name)
                    ?? throw new InvalidDataException($"Missing plan export {name}."));
                Console.WriteLine(args[0] switch
                {
                    "map-plan" => MapPlan.Create(Role(args[2])).Write(),
                    "pipeline-plan" => PipelineRecipe.Bind(args[2], Role).Write(),
                    _ => new PrefixSearchPlan(Role(args[2]), Role(args[3])).Write()
                });
                return 0;
            }
            if (args[0] is "plan" or "inspect")
            {
                ImmutableArray<NamedPlan> plans = [.. analysis.Functions.Select(
                    f => new NamedPlan(f.Name, LibraryPlanning.Create(f)))];
                string document = PlanDocument.Write(plans);
                Console.WriteLine(args[0] == "plan" ? document :
                    Inspect(project, analysis.Functions, plans, document, stream));
                return 0;
            }

            var image = Cil.Emit(project.Assembly, project.Type, analysis.Functions, stream);
            var runtime = File.ReadAllBytes(typeof(Monad.Runtime.Library).Assembly.Location);
            var api = Describe(project, analysis.Functions, image, runtime, stream);
            var xml = Documentation.Create(project, analysis.Functions);
            Publish(args[2], project.Assembly, image, runtime, api, xml);
            Console.WriteLine($"Built {project.Assembly}.dll with {analysis.Functions.Length} exports in {args[2]}");
            return 0;

            int Report(ImmutableArray<Diagnostic> errors) =>
                Write(errors.Select(d => new Issue(d.Code, d.Message,
                    d.Code is "MS5203" or "MS5204" or "MS5206" ? null : project.Locate(d.Span))).ToArray(), json);
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException
                                    or UnauthorizedAccessException or NotSupportedException or JsonException)
        {
            return Write([new("MS5299", e.Message, null)], json);
        }
    }

    private static int Write(Issue[] diagnostics, bool json)
    {
        bool success = diagnostics.Length == 0;
        if (json) Console.WriteLine(JsonSerializer.Serialize(new { success, diagnostics }, Json));
        else foreach (var issue in diagnostics)
        {
            string prefix = issue.Location is { } loc ? $"{loc.File}({loc.Line},{loc.Column}) " : "";
            Console.Error.WriteLine($"{prefix}{issue.Code} {issue.Message}");
        }
        return success ? 0 : 1;
    }

    // The executable document stays independent of frontends and backend policy.
    // Resolve locations from the same snapshots used by the binder. Never reread files.
    private static string Inspect(LibraryProject project, ImmutableArray<LibraryFunction> functions,
        ImmutableArray<NamedPlan> plans, string document, string? stream)
    {
        var specialization = stream == null ? null : Cil.SelectStream(functions, stream);
        using var plan = JsonDocument.Parse(document);
        return JsonSerializer.Serialize(new
        {
            schema = "monad.inspect.v1",
            planSha256 = Convert.ToHexStringLower(SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(document.ReplaceLineEndings("\n")))),
            document = plan.RootElement,
            sources = project.Sources.Select(source => new
            {
                source.Path, source.Text,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.Text)))
            }),
            exports = functions.Select((f, index) => new
            {
                f.Name,
                slots = f.Graph.Nodes.Select(n => new
                {
                    n.Id, location = project.Locate(n.Span), callSites = n.CallSites.Select(project.Locate)
                }),
                cpu = Cil.Decide(f),
                cil = Cil.DescribeBody(plans[index].Plan),
                stream = stream == f.Name ? DescribeStream(f.Name, specialization!) : null
            })
        }, Json);
    }

    private static byte[] Describe(LibraryProject project, ImmutableArray<LibraryFunction> functions,
        byte[] image, byte[] runtime, string? stream)
    {
        var names = project.Tree.Root.Functions.ToDictionary(f => f.Name.Text, StringComparer.Ordinal);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = functions.Any(f => f.ClrImports.Any(i => !i.Groups.IsDefault))
                ? "monadsharp.library.v2" : "monadsharp.library.v1",
            project.Assembly, project.Type,
            assemblySha256 = Convert.ToHexString(SHA256.HashData(image)),
            runtimeSha256 = Convert.ToHexString(SHA256.HashData(runtime)),
            exports = functions.Select(f => DescribeExport(f, LibraryPlanning.Create(f)))
        }, Json);

        object DescribeExport(LibraryFunction f, Plan plan) => new
        {
            f.Name, f.ReturnKind, f.IsAsync, f.ClrImports,
            cpu = Cil.Decide(f),
            stream = stream == f.Name ? DescribeStream(f.Name, StreamPlan.Create(plan)) : null,
            plan.Roots,
            access = plan.Steps.Where(s => !s.Activity.Groups.IsDefault).Select(s => new
            {
                s.Activity.Id, s.Activity.Resource, s.Activity.Groups, s.Predecessors
            }),
            summary = Documentation.Summary(project, names[f.Name]),
            location = project.Locate(names[f.Name].Name.Span),
            parameters = f.ParameterNames.Select((name, i) => new { name, kind = f.ParameterKinds[i] }),
            graph = new
            {
                f.Graph.Result,
                nodes = f.Graph.Nodes.Select(n => new
                {
                    n.Id, n.Op, n.Kind, n.Literal, n.Resource, n.Inputs, n.Guards, n.After,
                    location = project.Locate(n.Span),
                    callSites = n.CallSites.Select(project.Locate)
                })
            }
        };
    }

    private static object DescribeStream(string name, StreamPlan stream) => new
    {
        schema = "monad.stream.v1",
        method = name + "Stream", decisions = name + "Decisions", owned = name + "Owned",
        stream.Project, stream.Decide, stream.Tag, stream.Transform, stream.Payload, stream.Commit, stream.Invert,
        bindings = new[] { stream.Project, stream.Decide, stream.Transform, stream.Commit }
            .Select(slot => stream.Body.Steps[slot - 1].Activity)
            .Select(a => new { slot = a.Id, operation = a.Name, a.Resource }),
        ordering = "ordinal", lifetime = "borrowed-during-call", release = "commit-or-drain"
    };

    // Publish a complete set in a fresh directory. A failed build leaves the last
    // successful artifact untouched, including a version another process is using.
    internal static void Publish(string destination, string assembly, byte[] image, byte[]? runtime, byte[] api, byte[]? xml, byte[]? wasm = null, byte[]? runtimeConfig = null)
    {
        var output = new DirectoryInfo(destination);
        var parent = output.Parent ?? throw new IOException("An output subdirectory is required.");
        if (output.Exists && (output.LinkTarget != null || output.EnumerateFileSystemInfos().Any()))
            throw new IOException("Choose a new or empty output directory.");
        parent.Create();
        string stage = Path.Combine(parent.FullName, $".monad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            File.WriteAllBytes(Path.Combine(stage, assembly + ".dll"), image);
            if (runtime != null) File.WriteAllBytes(Path.Combine(stage, "Monad.Runtime.dll"), runtime);
            if (wasm != null) File.WriteAllBytes(Path.Combine(stage, assembly + ".wasm"), wasm);
            if (runtimeConfig != null) File.WriteAllBytes(Path.Combine(stage, assembly + ".runtimeconfig.json"), runtimeConfig);
            File.WriteAllBytes(Path.Combine(stage, "api.json"), api);
            if (xml != null) File.WriteAllBytes(Path.Combine(stage, assembly + ".xml"), xml);
            if (output.Exists) output.Delete(false);
            Directory.Move(stage, output.FullName);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }
}
