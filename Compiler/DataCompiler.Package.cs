// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    // Keep diagnostic locations out of the portable graph. A dependency
    // edit can invalidate a fold without requiring its caller to be rebound.
    internal readonly record struct FoldSite(string Target, TextSpan Span, Func<Diagnostic, InvalidDataException> Error);

    internal sealed record DeferredBody(string Name, Lazy<ImmutableArray<NamedPlan>> Plans,
        ImmutableArray<string> Dependencies = default)
    {
        internal bool EffectfulCalls { get; init; }
        internal ImmutableArray<FoldSite> Folds { get; init; } = [];

        // Includes calls pruned from the executable. Build-time admission
        // checks all named dependencies, even for a constant-false guard.
        internal ImmutableArray<string> BuildEdges { get; init; } = [];
    }

    internal static ImmutableArray<DeferredBody> BindUnit(GiveUnit unit, GivePackage.Export[] imports,
        GivePackage.RecordExport[] types, out ImmutableArray<GivePackage.Export> exports,
        out ImmutableArray<GivePackage.RecordExport> exposed, GiveTextMode textMode,
        out GiveSourceInfo info, IReadOnlyDictionary<string, DeferredBody> available,
        out ImmutableArray<DeferredBody> used, ConstantBuild build, out ConstantCost cost,
        out bool usesImportedElements, out bool privateCollections, bool console = false,
        ApplicationSites? sites = null, GivePackage.ComponentSelection? component = null,
        GivePackage.ConsoleBindings? consoleBindings = null)
    {
        if (unit.Parts.IsEmpty && unit.Templates.IsEmpty && textMode == GiveTextMode.Inline)
        {
            var inferred = InferPrivateCalls(unit.Root, unit.Templates);
            if (!ReferenceEquals(inferred, unit.Root)) unit = unit with { Root = inferred };
        }
        build.Recorder?.Documents?.Enter(unit);
        int? arity = null;
        if (console)
            unit = WithConsole(GiveTypeNames.Canonical(unit, types.Any(t => t.Type.Name.Text == "string")),
                default, out arity, consoleBindings?.SeparateInput == true);
        var analysis = new Analysis(true, [], unified: true, textMode)
        {
            Build = build, ConsoleArity = arity, ConsoleProvider = console ? consoleBindings?.ProviderNamespace : null,
            ConsoleHelpers = console && consoleBindings?.SeparateInput == true ? [] : null
        };
        var before = build.BeginUnit();
        analysis.BeginBuild(available);
        var plans = analysis.BindUnit(unit, imports, types, out exports, out exposed, sites);
        if (component != null && exports.SingleOrDefault(e => e.Name == component.Name) is { } selected)
            analysis.DescribeComponent(component, selected);
        if (console) CheckConsoleAccess(unit, analysis, default);
        used = analysis.EndBuild();
        cost = build.Cost - before;
        info = analysis.SourceInfo();
        usesImportedElements = analysis.UsesImportedElements;
        privateCollections = analysis.UsesPrivateCollections;
        return plans;
    }

    private sealed partial class Analysis
    {
        private bool retainedCalls;
        private IReadOnlyDictionary<string, string>? nestedOwners;
        // Record the permission actually used by the binder. The presence
        // of a public record in an import alone must never change a pin.
        public bool UsesImportedElements { get; private set; }
        // A demand-driven read cannot be promoted to an ordered obligation.
        // Keep this distinction through unused bodies and namespace imports.
        private readonly HashSet<Definition> includesRead = [];
        private readonly HashSet<Definition> includesOrdered = [];

        public ImmutableArray<DeferredBody> BindUnit(GiveUnit unit, GivePackage.Export[] imports,
            GivePackage.RecordExport[] types, out ImmutableArray<GivePackage.Export> exports,
            out ImmutableArray<GivePackage.RecordExport> exposed, ApplicationSites? sites = null)
        {
            retainedCalls = true;
            sourceNamespace = unit.Name;
            templateOwner = unit.TemplateLibrary;
            templateScope = unit.Templates;
            // Resolve argument ownership before choosing between an ordinary
            // helper and a helper that also needs a closed record layout.
            importedElements = unit.Templates.Scope.RetainedElements;
            var contextual = unit.Root.Types.Where(t => t.Kind != DeclarationKind.Static &&
                t.TypeParameter == null && Integral.Extended(t.Name.Text)).Select(t => (Name: t.Name.Text, Owner: unit.Name))
                .Concat(types.Where(e => Integral.Extended(e.Type.Name.Text)).Select(e => (e.Type.Name.Text, e.Owner)))
                .ToArray();
            // Each imported signature has already resolved its lexical type
            // names. Keep a consumer record from changing an imported ABI.
            if (contextual.Length != 0)
            {
                ImmutableHashSet<string> Conflicts(string origin) => contextual.Where(p => p.Owner != origin)
                    .Select(p => p.Item1).ToImmutableHashSet(StringComparer.Ordinal);
                types = [.. types.Select(e => e with
                {
                    Type = GiveTypeNames.Protect(e.Type, Conflicts(e.Owner)),
                    Validators = [.. e.Validators.Select(v => GiveTypeNames.Protect(v, Conflicts(e.Owner)))]
                })];
                imports = [.. imports.Select(e => e with
                {
                    Signature = GiveTypeNames.Protect(e.Signature, Conflicts(e.Owner))
                })];
            }
            // Column layout, record projection and result wrappers must all
            // see the same lexical types, including contextual primitives.
            if (types.Length != 0)
            {
                importedRecordTypes = new(StringComparer.Ordinal);
                foreach (var export in types)
                    if (!importedRecordTypes.TryAdd(export.Type.Name.Text, export))
                        throw new InvalidDataException($"Ambiguous record '{export.Type.Name.Text}'.");
            }
            if (unit.Root.Types.Any(t => t.IsUnion))
                unit = unit with { Root = WithUnionStorage(unit.Root) };
            exposedArrayType = name => unit.Exposes(name);
            BindArrayPorts(unit, imports);
            bool hasStorage = unit.Root.UsesGenericRecords || unit.Root.UsesArrays || arrayOwners.Count != 0;
            if (hasStorage)
            {
                unit = unit with { Root = ClosePackageRecords(unit, imports, types) };
                if (errors.Count != 0) throw unit.Error(Diagnostics()[0]);
            }
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            bool Builtin(string name) => name is "int" or "bool" or "long" or "text" or "bytes" or "lines" ||
                GiveTypeNames.Extended(name) && !owners.ContainsKey(name);
            foreach (var type in unit.Root.Types)
            {
                if (type.Kind == DeclarationKind.Static)
                {
                    if (unit.Exposes(type.Name.Text))
                        throw unit.Error(new("GV4004", "Static classes are local to the namespace.", type.Name.Span));
                    continue;
                }
                if (type.Kind is not (DeclarationKind.Record or DeclarationKind.Shape or DeclarationKind.Interface) ||
                    unit.Exposes(type.Name.Text) && (type.Kind != DeclarationKind.Record || type.BaseType != null ||
                    !type.Interfaces.IsEmpty || !type.Operations.IsEmpty || !type.Overrides.IsEmpty))
                    throw unit.Error(new("GV4004", "Expose a concrete record with owned operations. Keep contracts private to this namespace.", type.Name.Span));
                string owner = arrays.TryGetValue(type.Name.Text, out var array) ?
                    arrayOwners.GetValueOrDefault(array.Element, unit.Name) : unit.Name;
                if (!owners.TryAdd(type.Name.Text, owner))
                    throw unit.Error(new("GV4004", $"Duplicate type '{type.Name.Text}'.", type.Name.Span));
            }
            // Import public type contracts, never their private namespace.
            // A validator is callable only through its synthetic binder key.
            static string Hidden(string owner, string name) => "$" + owner + "." + name;
            foreach (var export in types)
            {
                var type = export.Type;
                if (!owners.TryAdd(type.Name.Text, export.Owner))
                    throw new InvalidDataException($"Ambiguous record '{type.Name.Text}'.");
                records.Add(type.Name.Text, type with
                {
                    Requirements = [.. type.Requirements.Select(t => t with { Text = Hidden(export.Owner, t.Text) })]
                });
            }
            // Intern validated record ports under their full identity. This
            // spelling is not a source identifier, so a caller can project a
            // published value but cannot synthesize a module-owned constructor.
            foreach (var import in imports.Where(e => e.Scalar))
            foreach (var type in import.Signature.ParameterTypes.Append(import.Signature.ReturnType!))
            {
                if (!type.Text.StartsWith("record.", StringComparison.Ordinal) || records.ContainsKey(type.Text))
                    continue;
                static SyntaxToken Token(string text) => new(TokenKind.Identifier, text, default, []);
                foreach (var (port, layout, _) in RecordLayout.Ports(type.Text))
                    records.TryAdd(port, new(Token(port), null, default)
                    {
                        Kind = DeclarationKind.Record,
                        Fields = [.. layout.Fields.Select(f =>
                            new FieldSyntax(Token(f.Child != null ? f.Port :
                                Integral.Extended(f.Type) && owners.ContainsKey(f.Type) ? "#" + f.Type : f.Type),
                                Token(f.Name), default))]
                    });
            }
            // Private helpers may speak the short name if it identifies
            // exactly one imported layout. Preserve the source token's span.
            var layouts = records.Keys.Where(t => t.StartsWith("record.", StringComparison.Ordinal))
                .ToLookup(t => t.Split('.')[1], StringComparer.Ordinal);
            if (owners.Keys.Any(layouts.Contains))
                throw new InvalidDataException("Ambiguous record between a source unit and a scalar port.");
            unit = GiveTypeNames.Canonical(unit, owners.ContainsKey("string") || layouts.Contains("string"));
            foreach (var type in unit.Root.Types)
            foreach (var field in type.Fields)
            {
                if (Builtin(field.Type.Text) || owners.GetValueOrDefault(field.Type.Text) == unit.Name) continue;
                if (type.Kind != DeclarationKind.Record || unit.Exposes(type.Name.Text) ||
                    !importedElements.Contains(field.Type.Text) && !arrays.ContainsKey(field.Type.Text))
                    throw unit.Error(new("GV4004",
                        "This nested field requires an owned value or a record in the same namespace.", field.Type.Span));
                nestedOwners = owners;
                UsesImportedElements = true;
            }
            SyntaxToken ResolvePort(SyntaxToken token)
            {
                if (!layouts.Contains(token.Text)) return token;
                var candidates = layouts[token.Text].ToArray();
                if (candidates.Length != 1)
                    throw new InvalidDataException($"Ambiguous imported record '{token.Text}'.");
                return token with { Text = candidates[0] };
            }
            var root = unit.Root with
            {
                Functions = [.. unit.Root.Functions.Select(f => unit.Exposes(f.Name.Text) ? f : f with
                {
                    ReturnType = f.ReturnType == null ? null : ResolvePort(f.ReturnType),
                    ParameterTypes = [.. f.ParameterTypes.Select(ResolvePort)]
                })]
            };
            var external = new Dictionary<Definition, (string Name, Effect Effect, string? Resource, ImmutableArray<string> Groups)>();
            void Declare(FunctionSyntax f, string name, bool barrier, Effect effect, string? resource, ImmutableArray<string> groups = default,
                string? declaration = null)
            {
                if (IsOperation(f.Name.Text) || f.ParameterTypes.Length > MaxParameters ||
                    !Portable(f) || functions.ContainsKey(f.Name.Text))
                    throw new InvalidDataException($"Conflicting or invalid declaration '{f.Name.Text}' in '{unit.Name}'.");
                // Imported functions are declared before local records. Shared
                // array products already have a checked layout at this point.
                TextKind? Kind(SyntaxToken t) => arrays.ContainsKey(t.Text) ? TextKind.Record : TypeOf(t);
                var definition = new Definition(f, Kind(f.ReturnType!), f.ParameterTypes.Select(Kind).ToArray())
                    { Visited = true, Barrier = barrier ? f.Name.Span : null };
                functions.Add(f.Name.Text, definition);
                if (effect != Effect.Pure) effectful.Add(definition);
                if (effect == Effect.Read) includesRead.Add(definition);
                if (effect == Effect.Ordered) includesOrdered.Add(definition);
                external.Add(definition, (name, effect, resource, groups));
                if (declaration != null) (importedDeclarations ??= []).Add(definition, declaration);
            }
            foreach (var export in types)
            {
                foreach (var validator in export.Validators)
                {
                    string key = Hidden(export.Owner, validator.Name.Text);
                    if (!functions.ContainsKey(key))
                        Declare(validator with { Name = validator.Name with { Text = key } },
                            $"call.{export.Owner}.{validator.Name.Text}", false, Effect.Pure, null);
                }
                foreach (var member in export.Type.Members)
                {
                    string key = export.Type.Name.Text + "." + member.Name.Text;
                    Declare(member with { Name = member.Name with { Text = key } },
                        $"call.{export.Owner}.{key}", false, Effect.Pure, null, declaration: export.Owner);
                }
            }
            foreach (var import in imports)
            {
                Declare(import.Signature, (import.Scalar ? "scalar." : "call.") + import.Name, import.Barrier, Effect.Pure, null, declaration: import.Owner);
                if (import.HasEffects) effectful.Add(functions[import.Signature.Name.Text]);
                if (import.IncludesRead) includesRead.Add(functions[import.Signature.Name.Text]);
                if (import.IncludesOrdered) includesOrdered.Add(functions[import.Signature.Name.Text]);
            }
            // Internal view slots can only refer to this frame. Validate
            // every published, private and host signature, including unused ones.
            foreach (var proc in root.Functions.Concat(root.Types.SelectMany(t => t.Members))
                .Concat(unit.Hooks.Select(h => h.Signature)))
            {
                var borrow = proc.ParameterTypes.Append(proc.ReturnType).FirstOrDefault(t => t?.Text == "view");
                if (borrow != null)
                    throw unit.Error(new("GV4002",
                        "A borrowed view cannot cross a retained call. Use bytes and pass Retain(view).", borrow.Span));
            }
            foreach (var hook in unit.Hooks)
            {
                if (hasStorage)
                    foreach (var port in hook.Signature.ParameterTypes.Append(hook.Signature.ReturnType!))
                        if (!Builtin(port.Text))
                            throw unit.Error(new("GV4002", "Read hooks with private storage require owned scalar ports.", port.Span));
                if (hook.Signature.Name.Text.Contains('.'))
                {
                    statics.Add(hook.Signature.Name.Text.Split('.')[0]);
                    if (ConsoleArity == null || ConsoleOperations.Find(hook.Signature.Name.Text)?.Role == ConsoleRole.Output)
                        statementCalls.Add(hook.Signature.Name.Text);
                }
                Declare(hook.Signature, $"host.{unit.Name}.{hook.Signature.Name.Text}", false, hook.Effect, hook.Resource, hook.Groups);
            }

            if (root.UsesClosedGenerics)
            {
                root = CloseGenerics(root, unit.Name);
                if (errors.Count != 0) throw unit.Error(Diagnostics()[0]);
            }
            root = UpdateBodies(root);
            if (errors.Count != 0) throw unit.Error(Diagnostics()[0]);
            foreach (var f in root.Functions.Concat(root.Types.SelectMany(t => t.Members)))
                if (!Portable(f))
                    throw unit.Error(new("GV4002",
                        "A retained call needs owned scalar types or visible record ports.", f.Name.Span));
            foreach (var type in root.Types)
                if (functions.ContainsKey(type.Name.Text))
                    throw new InvalidDataException($"Conflicting imported function and type '{type.Name.Text}'.");
            var labels = ResultLabels(root.Types);
            buildOwner = unit.Name;
            exported = name => unit.Exposes(name);
            buildPort = Port;
            buildRecordOwners = owners;
            buildExternal = external;
            CheckPreparedFunctions(root, exported);
            if (collectingWrites != null)
            {
                exports = [];
                exposed = [];
                return [];
            }
            if (errors.Count > 0) throw unit.Error(Diagnostics()[0]);

            var functionPorts = root.Functions.Where(f => unit.Public.Contains(f.Name.Text) &&
                    f.Name.Text != "main" && f.MutParameter == null && f.ConstantKeyword == null)
                .SelectMany(f => f.ParameterTypes.Append(f.ReturnType!)).ToHashSet();
            GiveUnit.CheckSignatures(root, unit.Public, unit.Internal, (type, isPublic) =>
            {
                if (isPublic && arrays.TryGetValue(type.Text, out var array) && arrayOwners.ContainsKey(array.Element))
                    return;
                if (isPublic && functionPorts.Contains(type) &&
                    importedRecordTypes?.GetValueOrDefault(type.Text)?.ContainsArrays == true) return;
                if (!Builtin(type.Text) && (owners.GetValueOrDefault(type.Text) != unit.Name || !unit.Exposes(type.Text, !isPublic)))
                {
                    string access = isPublic ? "Public" : "Internal";
                    string reason = unit.Internal.Contains(type.Text) ? "internal" : "private or foreign";
                    throw unit.Error(new("GV4011",
                        $"{access} signatures cannot expose {reason} type '{DisplayRecord(type.Text)}'.", type.Span));
                }
            });
            var published = ImmutableArray.CreateBuilder<GivePackage.RecordExport>();
            foreach (var type in root.Types.Where(t => unit.Exposes(t.Name.Text)))
            {
                if (type.Requirements.Any(r => external.ContainsKey(functions[r.Text])))
                    throw new InvalidDataException("Public record validators must be local functions.");
                published.Add(new(unit.Name, type, [.. type.Requirements.Select(r => functions[r.Text].Syntax)])
                {
                    ResultLabel = labels?.GetValueOrDefault(type.Name.Text),
                    ContainsArrays = ContainsArray(type.Name.Text),
                    ArrayElements = [.. type.Fields.Where(f => arrays.ContainsKey(f.Type.Text))
                        .Select(f => arrays[f.Type.Text].Element).Distinct(StringComparer.Ordinal)
                        .Select(e => (e, !records.ContainsKey(e)))]
                });
            }
            exposed = published.ToImmutable();

            foreach (var fn in contractHelpers.Concat(validators.Values.SelectMany(v => v)))
                if (effectful.Contains(fn))
                    throw unit.Error(new("GV4003", "Function contracts cannot call host hooks.", fn.Syntax.Name.Span));
            var hostLocals = lambdaBodies.Where(effectful.Contains).ToHashSet();
            // Only the duplex experiment admits private functions from the
            // caller. Keep effectful provider imports at the entry boundary.
            if (ConsoleHelpers != null)
                foreach (var f in unit.Root.Functions)
                    if (f is { DeclaringType: null, MutParameter: null, TemplateOwner: null } &&
                        !unit.Exposes(f.Name.Text) && functions.TryGetValue(f.Name.Text, out var helper) &&
                        effectful.Contains(helper) && !helper.Steps.Any(s =>
                            s.Callee is { } target && effectful.Contains(target) && IsConsoleProvider(target)))
                        ConsoleHelpers.Add(helper);
            bool effectfulCalls = false;
            var definitions = new List<Definition>();
            foreach (var step in loopSteps.Values) Register(step);
            foreach (var closure in lambdaBodies) Register(closure);
            var visible = ImmutableArray.CreateBuilder<GivePackage.Export>();
            foreach (var f in root.Functions.Concat(inferredDefinitions.Select(d => d.Syntax)))
            {
                var fn = functions[f.Name.Text];
                if (unit.Exposes(f.Name.Text))
                {
                    var export = new GivePackage.Export(unit.Name, f, fn.Barrier != null, HasEffects: effectful.Contains(fn),
                        IncludesRead: includesRead.Contains(fn), IncludesOrdered: includesOrdered.Contains(fn))
                    {
                        ArrayElements = [.. f.ParameterTypes.Append(f.ReturnType!)
                            .Where(t => arrays.ContainsKey(t.Text)).Select(t => arrays[t.Text].Element)
                            .Distinct(StringComparer.Ordinal).Select(e => (e, arrayOwners[e]))],
                        ArrayRecords = [.. f.ParameterTypes.Append(f.ReturnType!)
                            .Where(t => !arrays.ContainsKey(t.Text) && ContainsArray(t.Text))
                            .Select(t => (t.Text, owners[t.Text])).Distinct()],
                        IsEntry = f.MutParameter == null && OwnedScalar(fn.Result) && fn.Parameters.All(OwnedScalar)
                    };
                    // CheckSignatures has already checked public visibility
                    // transitively. Keep the source contract independent of
                    // the result actually emitted by the retained lowerer.
                    if (f.MutParameter == null && unit.Public.Contains(f.Name.Text) && !ContainsArray(f.ReturnType!.Text) &&
                        !ContainsUnion(f.ReturnType.Text) && owners.ContainsKey(f.ReturnType.Text) &&
                        f.ParameterTypes.All(p => Builtin(p.Text)))
                        export = export with { RecordResult = new(() => new(unit.Name + "." + f.Name.Text,
                            [.. f.ParameterTypes.Select(p => p.Text)], Port(f.ReturnType.Text))) };
                    visible.Add(export);
                }
                Register(fn);
            }
            foreach (var type in root.Types)
            foreach (var member in type.Members)
            {
                string key = type.Name.Text + "." + member.Name.Text;
                Register(functions[key]);
            }
            foreach (var method in dispatch.Values)
            {
                if (!method.Relative) Register(method.Entry);
                foreach (var instance in method.Instances.Values) Register(instance);
            }
            ExpandHostLocals(hostLocals);
            // An inline lambda can put an ordinary helper under a private
            // recovery or Require operand. At this point all inherited
            // boundaries are known. No host operation may cross such a cut.
            if (hostLocals.Count != 0)
                foreach (var fn in definitions) CheckPrivateEffects(fn);
            exports = visible.ToImmutable();
            return Defer(definitions, unit.Name, Port, name => owners.ContainsKey(name) || Outcome(name),
                external, unit.Error, BuildEdges, sites ?? Build.Recorder?.Documents?.Sites ?? Build.Sites, effectfulCalls);

            // An implicit Option or Result has no source export. Keep its
            // descriptor local just like any private record in this unit.
            bool Outcome(string name) => recordResults.ContainsKey(name) ||
                ScalarOutcomes.ContainsKey(name) && records.ContainsKey(name) && (IsOption(name) || IsResult(name));

            void CheckPrivateEffects(Definition fn)
            {
                foreach (var step in fn.Steps)
                    if (step.PrivateUntil != 0 && step.Callee is { } target && effectful.Contains(target))
                        throw unit.Error(new("GV4003",
                            "Keep host work outside a private Require, Recover or Attempt operand. Use a guarded branch.", step.Span));
            }

            void Register(Definition fn)
            {
                CheckPrivateEffects(fn);
                // Even an unused call may violate a host boundary. Validate this
                // before the target verifier sees only reachable definitions.
                foreach (var step in fn.Steps)
                    if (step.Target != null && effectful.Contains(step.Target) && !hostLocals.Contains(step.Target) &&
                        (!external.TryGetValue(step.Target, out var binding) || binding.Effect == Effect.Pure))
                    {
                        if (OriginalLayout || (ConsoleArity != null && !IsConsoleProvider(step.Target) && !IsConsoleHelper(step.Target)) ||
                            step.Target.Syntax.MutParameter != null)
                            throw unit.Error(new("GV4003",
                                "Use an ordinary helper in current Give source or call the host hook directly.", step.Span));
                        // The callee may contribute one kind of host work.
                        // Read-only helpers add no completion roots, even if
                        // their caller also owns an ordered operation.
                        if (includesRead.Contains(step.Target) && includesOrdered.Contains(step.Target))
                            throw unit.Error(new("GV4003",
                                "Keep reads and ordered work in separate helpers or directly in the entry.", step.Span));
                        effectfulCalls = true;
                    }
                definitions.Add(fn);
            }

            bool Portable(FunctionSyntax fn) => fn.ReturnType != null &&
                fn.ParameterTypes.Append(fn.ReturnType).All(t => Builtin(t.Text) || records.ContainsKey(t.Text) ||
                    owners.ContainsKey(t.Text) || ScalarOutcomes.ContainsKey(t.Text) ||
                    t.Text.EndsWith("Result", StringComparison.Ordinal) && owners.ContainsKey(t.Text[..^6]));

            string Port(string name) => owners.TryGetValue(name, out var owner)
                ? RetainedDescriptor(name) + "@unit." + owner
                : recordResults.TryGetValue(name, out var payload) && owners.TryGetValue(payload, out var origin)
                    ? ResultDescriptor(name, payload, labels) + "@unit." + origin
                : Outcome(name) ? DescribeRecord(name) + "@unit." + unit.Name : GiveTypeNames.Spelling(name);
        }

        // Only private contract views carry selectors. A source field cannot
        // name one and concrete values retain their declared layout.
        private string RetainedDescriptor(string name)
        {
            string descriptor = DescribeRecord(name, nestedOwners);
            var type = records[name];
            int count = Methods(type).Length;
            if (count == 0) return descriptor;
            var names = type.Fields.Select(f => f.Name.Text).ToHashSet(StringComparer.Ordinal);
            var result = new System.Text.StringBuilder(descriptor);
            int next = 0;
            for (int i = 0; i < count; i++)
            {
                string field;
                do field = "_Method" + (++next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                while (!names.Add(field));
                result.Append('.').Append(field).Append(".int");
            }
            return result.ToString();
        }

        private static ImmutableArray<DeferredBody> Defer(IEnumerable<Definition> definitions, string owner,
            Func<string, string> Port, Func<string, bool> localRecord,
            Dictionary<Definition, (string Name, Effect Effect, string? Resource, ImmutableArray<string> Groups)> external,
            Func<Diagnostic, InvalidDataException> error,
            Func<Definition, ImmutableArray<string>>? buildEdges = null, ApplicationSites? sites = null, bool effectfulCalls = false)
        {
            var table = new Dictionary<string, DeferredBody>(StringComparer.Ordinal);
            foreach (var fn in definitions)
            {
                string name = fn.Syntax.BodyName;
                var dependencies = new HashSet<string>(StringComparer.Ordinal);
                List<FoldSite>? folds = null;
                foreach (var s in fn.Steps)
                {
                    if ((s.Target ?? s.FoldStep) is { } target)
                    {
                        string nameInPackage;
                        if (!external.TryGetValue(target, out var import)) nameInPackage = owner + "." + target.Syntax.BodyName;
                        else if (import.Name.StartsWith("call.", StringComparison.Ordinal)) nameInPackage = import.Name[5..];
                        else continue;
                        dependencies.Add(nameInPackage);
                        if (s.FoldStep != null) (folds ??= []).Add(new(nameInPackage, s.Span, error));
                    }
                    else if (Iteration.IsOperation(s.Op)) dependencies.Add(owner + "." + s.Resource);
                }
                table.Add(name, new(owner + "." + fn.Syntax.BodyName, new(() =>
                    Retain(fn, owner, Port, localRecord, external, error, Step, sites)), [.. dependencies])
                    {
                        BuildEdges = buildEdges?.Invoke(fn) ?? [], EffectfulCalls = effectfulCalls,
                        Folds = folds == null ? [] : [.. folds]
                    });
            }
            return [.. table.Values];

            Plan Step(string key)
            {
                if (!table.TryGetValue(key, out var body) || body.Plans.Value is not [.., var step] || step.Name != body.Name)
                    throw new InvalidDataException("A loop requires one complete private step.");
                return step.Plan;
            }
        }

        private static ImmutableArray<NamedPlan> Retain(Definition fn, string owner, Func<string, string> Port,
            Func<string, bool> localRecord,
            Dictionary<Definition, (string Name, Effect Effect, string? Resource, ImmutableArray<string> Groups)> external,
            Func<Diagnostic, InvalidDataException> error, Func<string, Plan> iteration, ApplicationSites? sites)
        {
            if (fn.LocalExpansionLimit is { } limit)
                throw error(new("GV2039", $"Expanded local calls exceed the {EntryPackage.MaxBytes}-byte package budget.", limit));
            int n = fn.Parameters.Length;
            var activities = ImmutableArray.CreateBuilder<Activity>();
            // A synthetic step or capture can carry a primitive whose spelling
            // is a record in the enclosing unit. Its bound kind is authoritative.
            string BoundPort(TextKind? kind, string? product) => kind == TextKind.Record
                ? Port(product ?? throw new InvalidDataException("Missing bound record type."))
                : Name(kind!.Value);

            string RecordPort(Instruction step)
            {
                if (step.Target is { } target) return BoundPort(target.Result, target.ResultProduct);
                if (step.FoldStep != null || step.IterationBody != null) return activities[step.Inputs[1]].Type;
                return step.Op switch
                {
                    "BlockState" => "locals." + string.Join('.', step.Inputs.Select(i => activities[i].Type)),
                    "BlockResult" or "Select" => activities[step.Inputs[1]].Type,
                    "Copy" or "Recover" => activities[step.Inputs[0]].Type,
                    "Field" or "CaptureRecord" or "ResultPayload" when step.Resource != null => Port(step.Resource),
                    "Record" when step.Resource != null && localRecord(step.Resource) => Port(step.Resource),
                    _ => throw error(new("GV4003",
                        $"Unsupported retained record producer '{step.Op}'. Use a checked scalar part.", step.Span))
                };
            }

            for (int i = 0; i < n; i++)
                activities.Add(new(i + 1, Form.Argument, "Parameter", BoundPort(fn.Parameters[i], fn.ParameterProduct(i)),
                    [], [], [], Literal: i));
            var required = ImmutableArray.CreateBuilder<int>();
            bool observeRecords = false;
            foreach (var step in fn.Steps)
            {
                int id = activities.Count + 1;
                if (step.Target == null && step.Op == "Unbound")
                    throw error(new("GV2012", "An open operation needs an implementation before linking.", step.Span));
                if (step.Resource != null && step.FoldStep == null &&
                    step.Op is not ("Field" or "Record" or "CaptureRecord" or "ResultPayload") &&
                    !Iteration.IsOperation(step.Op) || step.PrivateUntil != 0 &&
                    (step.Callee?.Barrier != null || step.Target != null &&
                        external.TryGetValue(step.Target, out var hook) && hook.Effect != Effect.Pure))
                    throw error(new("GV4003",
                        "Unsupported entry operation.", step.Span));
                var scope = step.Context;
                var kind = step.Target != null ? Form.Apply : step.Op switch
                {
                    "Const" or "Text" or "Bytes" or "Lines" => Form.Constant, "Select" => Form.Select, _ => Form.Apply
                };
                string name = step.Op;
                Effect effect = Effect.Pure;
                string? resource = null;
                ImmutableArray<string> groups = default;
                if (step.Target is { } target)
                {
                    if (external.TryGetValue(target, out var binding)) (name, effect, resource, groups) = binding;
                    else name = $"call.{owner}.{target.Syntax.BodyName}";
                }
                if (step.FoldStep is { } fold)
                {
                    string key = owner + "." + fold.Syntax.BodyName;
                    if (external.TryGetValue(fold, out var imported))
                    {
                        if (!imported.Name.StartsWith("call.", StringComparison.Ordinal))
                            throw error(new("GV4003", "A fold step must be an ordinary pure function.", step.Span));
                        key = imported.Name[5..];
                    }
                    name = step.Op + "." + key;
                }
                if (step.Target == null && Iteration.IsOperation(step.Op))
                {
                    name = $"{step.Op}.{owner}.{step.Resource}";
                    (effect, resource) = Iteration.Effects(iteration(step.Resource!));
                }
                if (step.Op == "Field" && step.Target == null) name = "Field." + step.Literal;
                observeRecords |= step.Target == null && step.Kind == TextKind.Record &&
                    step.Op is "Recover" or "CaptureRecord" or "ResultPayload";
                string type = step.Kind == TextKind.Record ? RecordPort(step) : Name(step.Kind!.Value);
                if (step.Target == null && step.Op is "IterationResult" or "BlockResult") type = "iteration." + type;
                if (step.PrivateUntil == 0 && (scope.Required || step.Callee?.Barrier != null)) required.Add(id);
                activities.Add(new(id, kind, name, type,
                    [.. step.Inputs.Select(slot => slot + 1)], scope.Guards.IsDefault ? [] : scope.Guards,
                    [.. Enumerable.Range(scope.Start, scope.End - scope.Start)
                        .Where(j => fn.Steps[j].PrivateUntil == 0 || id - n - 1 < fn.Steps[j].PrivateUntil)
                        .Select(j => n + j + 1)], effect, resource, kind == Form.Constant ? step.Literal : null)
                        { Groups = groups, Text = step.Text, Bytes = step.Bytes });
            }
            int result = fn.Output + 1;
            if (fn.Barrier != null && fn.IsStep)
            {
                // The private step result must stay in final position. Its
                // predecessors commit each admitted visit's serial work.
                activities[result - 1] = activities[result - 1] with { After = required.ToImmutable() };
            }
            else if (fn.Barrier != null)
            {
                activities.Add(new(activities.Count + 1, Form.Apply, "Copy", BoundPort(fn.Result, fn.ResultProduct),
                    [result], [], required.ToImmutable()));
                result = activities.Count;
            }
            TextSpan[]? expanded = null;
            if (observeRecords) activities = ObserveRecords(fn, activities, ref result, out expanded);
            string method = owner + "." + fn.Syntax.BodyName;
            var body = activities.ToImmutable();
            // Retain named calls first. Prefer the existing linear layout when
            // it fits. A long guard can cross every possible suffix cut.
            TextSpan[]? Spans() => sites == null ? null : expanded ?? fn.Steps.Select(s => s.Span).ToArray();
            if (fn.IsStep && body.Length > MaxSteps)
                return PartitionStep(method, body, result, sites, Spans(), n);
            var parts = TrySplit(method, body, result);
            if (parts.IsEmpty)
                return PartitionRegions(method, body, result, sites, Spans(), n, fn.Syntax.ConstantKeyword != null);
            sites?.Remember(parts, expanded ?? fn.Steps.Select(s => s.Span), fn.Syntax.ConstantKeyword != null,
                fn.IsLambda || fn.IsStep || expanded != null ? null : fn.Syntax);
            return RecordCallSites(fn, parts, expanded);
        }
    }
}
