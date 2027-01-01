// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        public bool UsesBuildEvaluation { get; private set; }
        public bool UsesLineConstants { get; private set; }
        internal ConstantBuild Build { get; init; } = new(new());

        private void ResolveConstant(Definition fn, bool retained)
        {
            Build.Cancellation.ThrowIfCancellationRequested();
            try
            {
                Build.Recorder?.Begin(fn.Syntax, retained);
                if (retained) BuildConstant(fn);
                else FoldConstant(fn);
            }
            catch (CheckedWorkLimitException error)
            {
                errors.Add(ConstantBuild.Exhausted(fn.Syntax.Name.Text, fn.Syntax.ReturnExpression!.Span, error));
            }
        }
        private string buildOwner = "Program";
        private Func<string,string>? buildPort;
        private IReadOnlyDictionary<string, string>? buildRecordOwners;
        private Dictionary<Definition, (string Name, Effect Effect, string? Resource,
            ImmutableArray<string> Groups)>? buildExternal;

        private readonly Dictionary<Definition, ImmutableArray<Definition>> declaredCalls = [];
        private Func<string, bool>? exported;
        private IReadOnlyDictionary<string, DeferredBody>? availableBodies;
        private readonly Dictionary<string, DeferredBody> buildImports = new(StringComparer.Ordinal);

        internal void BeginBuild(IReadOnlyDictionary<string, DeferredBody> available) => availableBodies = available;
        internal ImmutableArray<DeferredBody> EndBuild()
        {
            availableBodies = null;
            return [.. buildImports.Values];
        }

        private void RememberCalls(Definition fn)
        {
            if (buildExternal == null) return;
            var children = fn.Steps.Select(s => s.Callee ?? s.FoldStep).OfType<Definition>().Distinct().ToImmutableArray();
            if (!children.IsEmpty) declaredCalls.Add(fn, children);
        }

        private ImmutableArray<string> BuildEdges(Definition fn) =>
            !declaredCalls.TryGetValue(fn, out var children) ? [] :
                [.. children.Select(c => buildExternal!.TryGetValue(c, out var binding)
                    ? binding.Name : "call." + buildOwner + "." + c.Syntax.BodyName)];

        // A private initializer changing its internal loops or lambdas must
        // not renumber unrelated deployed bodies. Keep the already allocated
        // names (including holes for user declarations), putting staging-only
        // bodies last. This runs only for the new source capability.
        private void OrderGeneratedBodies(HashSet<Definition> staged)
        {
            if (loopSteps.Count == 0 && lambdaBodies.Count == 0) return;
            var roots = dependencyOrder.Where(f => !f.IsStep && !f.IsLambda &&
                (!staged.Contains(f) || f.Syntax.Name.Text == "main" || exported?.Invoke(f.Syntax.Name.Text) == true));
            staged.ExceptWith(Closure(roots));
            if (!staged.Any(f => f.IsStep || f.IsLambda)) return;
            var steps = loopSteps.Values.ToArray();
            Reorder(steps);
            Reorder(lambdaBodies);
            loopSteps.Clear();
            foreach (var step in steps) loopSteps.Add(step.Syntax.Name.Text, step);
            foreach (var owner in dependencyOrder)
            for (int i = 0; i < owner.Steps.Count; i++)
            {
                var op = owner.Steps[i];
                if (op.IterationBody is { } body)
                    owner.Steps[i] = op with { Resource = body.Syntax.Name.Text };
            }

            void Reorder(IEnumerable<Definition> generated)
            {
                var ordered = generated.OrderBy(b => b.Syntax.Name.Text.Length)
                    .ThenBy(b => b.Syntax.Name.Text, StringComparer.Ordinal).ToArray();
                var labels = ordered.Select(b => b.Syntax.Name.Text).ToArray();
                int index = 0;
                foreach (var b in ordered.OrderBy(staged.Contains))
                    b.NameGeneratedBody(labels[index++]);
            }
        }

        // Pin all imported bodies used in this evaluation, not just the
        // signature visible to a normal (unevaluated) runtime call site.
        private IEnumerable<DeferredBody> BuildDependencies(HashSet<Definition> closure)
        {
            if (buildExternal == null) return [];
            var pending = new Stack<string>(closure.Where(buildExternal.ContainsKey).Select(f => buildExternal[f].Name));
            var found = new Dictionary<string, DeferredBody>(StringComparer.Ordinal);
            while (pending.TryPop(out var edge))
            {
                if (!edge.StartsWith("call.", StringComparison.Ordinal) ||
                    availableBodies == null || !availableBodies.TryGetValue(edge[5..], out var body))
                    throw new InvalidDataException($"Cannot use '{edge}' in a closed build computation. Only verified source definitions are available.");
                if (!found.TryAdd(body.Name, body)) continue;
                buildImports[body.Name] = body;
                foreach (string dependency in body.BuildEdges) pending.Push(dependency);
            }
            return found.Values;
        }

        // Compile from bound identities, including private loop steps. Never
        // invoke a source callback or attach an application's providers here.
        private void BuildConstant(Definition fn)
        {
            UsesBuildEvaluation = true;
            string name = fn.Syntax.Name.Text;
            var span = fn.Syntax.ReturnExpression!.Span;
            try
            {
                var closure = Closure([fn]);
                if (closure.Any(effectful.Contains))
                    throw new InvalidDataException("A build initializer needs a closed, pure computation without host bindings.");
                string Port(string t) => buildPort != null ? buildPort(t) :
                    records.ContainsKey(t) ? RetainedDescriptor(t) + "@unit.Program" : GiveTypeNames.Spelling(t);

                var dependencies = BuildDependencies(closure);
                var local = closure.Where(f => buildExternal?.ContainsKey(f) != true);
                // Temporary initializer plans can be discarded immediately after
                // their recording. Only imported factories need unit-long sites.
                var sites = Build.Recorder == null ? null : new ApplicationSites();
                var bodies = Defer(local, buildOwner, Port, records.ContainsKey, buildExternal ?? [],
                    d => new InvalidDataException(d.Message), sites: sites).Concat(dependencies);
                string root = buildOwner + "." + name;
                ImmutableArray<EntryRecordResult> publication = [];
                string? privateOutput = null;
                if (fn.ResultProduct is { } type)
                {
                    string output = Port(type);
                    string owner = buildRecordOwners?.GetValueOrDefault(type) ?? buildOwner;
                    // Scoped linking relocates a private initializer to Module.Name.
                    // Its layout still belongs to the original checked port.
                    if (!root.AsSpan(0, root.LastIndexOf('.')).SequenceEqual(owner))
                    {
                        // Only the declaring unit can publish this port. Keep the initializer
                        // and all bound calls in the consumer. This one checked forwarding
                        // call exists only in the evaluator, never in either unit's exports.
                        var call = new Activity(1, Form.Apply, "call." + root, output, [], [], []);
                        root = PublicationName(owner, bodies);
                        var entry = new NamedPlan(root, Plan.Create([call], 1));
                        bodies = bodies.Append(new(root, new(() => [entry])));
                    }
                    if (nestedOwners != null && RecordLayout.Ports(output).First().Layout.HasUnitOverrides)
                        privateOutput = output;
                    else publication = [new(root, [], output)];
                }
                // A private field can have a different defining unit. The
                // complete initializer still settles once and charges every
                // leaf, but its result cannot be a public record contract.
                var package = privateOutput == null ? GivePackage.Emit(bodies, [root], recordResults: publication) : null;
                var plans = package?.Definitions ?? GivePackage.InitializerPlans(bodies, root);
                usesBuildFold |= package?.UsesRetainedFolds ??
                    plans.Any(p => p.Plan.Steps.Any(s => ScalarPlan.FoldName(s.Activity.Name) != null));
                var trace = Build.Recorder == null ? null : new CheckedEntryTrace(Build.Recorder.Remaining);
                object value;
                try
                {
                    if (privateOutput != null)
                        value = EntryRunner.EvaluatePrivateConstant(plans, root, privateOutput, Build.Cancellation, Build.Meter, trace);
                    else
                    {
                        var linked = package!.Link([root], [])[root];
                        var runner = new EntryRunner(linked, static (_,_) =>
                            throw new InvalidDataException("No host is available during constant evaluation."), null, 0);
                        value = trace != null ? runner.RunRecorded(Build.Cancellation, Build.Meter, trace) :
                            runner.RunChecked([], Build.Cancellation, null, Build.Meter);
                    }
                }
                finally
                {
                    if (trace != null && Build.Recorder is { } recorder)
                        recorder.RecordEvaluation(trace, plans, sites!);
                }
                Freeze(fn, ValueOf(value), reserved:true);
            }
            catch (Exception e) when (ScalarRunner.Classify(e) != null)
            {
                Error("GV2015", span, $"Invalid constant '{name}' ({ScalarRunner.Classify(e)}). {e.Message}");
            }
        }

        private static Constant ValueOf(object value) => value switch
        {
            bool b => new(b ? 1 : 0),
            string s => new(0, Text:s),
            byte[] data => new(0, Bytes:data),
            PublishedRecord record => new(0, Product:record),
            string[] lines => new(0, Lines:lines),
            _ => new(Integral.Number(value))
        };

        // Namespace paths may already use 198 of the 200 allowed characters.
        // Try the shortest publication names first.
        private static string PublicationName(string owner, IEnumerable<DeferredBody> imports)
        {
            const string letters = "_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
            var used = imports.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string prefix in letters.Select(c => c.ToString()).Prepend(""))
            foreach (char c in letters)
            {
                string candidate = owner + "." + prefix + c;
                if (EntryRegistry.Qualified(candidate) && !used.Contains(candidate)) return candidate;
            }
            throw new InvalidDataException("No free build entry name in the record's namespace.");
        }

        // Publication is strict and recursively checked by the entry runner.
        // Reproduce the original scalar representation for each owned leaf.
        private void Freeze(Definition fn, Constant value, bool reserved = false)
        {
            var span = fn.Syntax.ReturnExpression!.Span;
            int bytes = 0;
            fn.Steps.Clear();
            fn.Barrier = null;
            fn.Output = Add(value, fn.Result!.Value, fn.ResultProduct);
            fn.Size = new(fn.Steps.Count, 1, 0, 0, null, bytes);
            if (bytes > TextConstants.MaxBodyBytes)
            {
                Error("GV2024", span, $"Constant '{fn.Syntax.Name.Text}' requires {bytes} UTF-8 or binary bytes, exceeding {TextConstants.MaxBodyBytes} allowed bytes.");
                return;
            }
            if ((foldedLiteralBytes += bytes) > TextConstants.MaxPackageBytes)
            {
                Error("GV2024", span, $"Named constants require {foldedLiteralBytes} bytes, exceeding {TextConstants.MaxPackageBytes} allowed bytes.");
                return;
            }
            NoteConstant(fn, value);
            Build.Recorder?.Frozen(Preview(value));

            int Append(string op, TextKind kind, int[] inputs, int? literal = null,
                string? text = null, ByteConstant? payload = null, string? record = null)
            {
                int i = fn.Steps.Count;
                fn.Steps.Add(new(op, kind, inputs, span, default, null, literal, record, Text:text, Bytes:payload));
                return i;
            }
            int Part(int x) => Append("Const", TextKind.Int, [], x);
            int Add(Constant item, TextKind kind, string? type)
            {
                if (item.Product is { } product)
                {
                    if (type == null || !boundFields.TryGetValue(type, out var fields) || product.Type != type ||
                        product.Fields.Count != fields.Length)
                        throw new InvalidDataException("Constant result does not match its declared record.");
                    var inputs = new int[fields.Length];
                    for (int i = 0; i < inputs.Length; i++)
                    {
                        var field = fields[i];
                        if (!product.Fields.TryGetValue(field.Name, out var member) || field.Kind is not { } memberKind)
                            throw new InvalidDataException("Missing or invalid constant field.");
                        inputs[i] = Add(ValueOf(member), memberKind, field.Product);
                    }
                    return Append("Record", TextKind.Record, inputs, record:type);
                }
                if (kind == TextKind.Lines)
                {
                    var payload = LineConstants.Encode(item.Lines ?? throw new InvalidDataException("Expected lines."));
                    UsesLineConstants = true;
                    if (!reserved) Build.Meter.Publish(payload.Length);
                    bytes += payload.Length;
                    return Append("Lines", kind, [], payload:payload);
                }
                long length = kind switch
                {
                    TextKind.Bytes => item.Bytes!.Value.Length,
                    TextKind.Text => Encoding.UTF8.GetByteCount(item.Text!),
                    TextKind.Bool or TextKind.Bit or TextKind.SByte or TextKind.Byte => 1,
                    TextKind.Short or TextKind.UShort => 2,
                    TextKind.Long or TextKind.ULong => 8,
                    _ => 4
                };
                if (!reserved) Build.Meter.Publish(length);
                if (item.Bytes is { } octets)
                {
                    bytes += octets.Length;
                    return Append("Bytes", TextKind.Bytes, [], payload:new(octets.Span));
                }
                if (item.Text is { } text)
                {
                    bytes += Encoding.UTF8.GetByteCount(text);
                    return Append("Text", TextKind.Text, [], text:text);
                }
                Int128 n = item.Number;
                if (Extended(kind) && n <= int.MaxValue) return Append("Const", kind, [], checked((int)n));
                if (kind is TextKind.Long or TextKind.ULong or TextKind.UInt)
                {
                    int[] halves = [Part(unchecked((int)(n >> 32))), Part(unchecked((int)n))];
                    if (kind == TextKind.ULong) return Append("ConstU64", kind, halves);
                    int wide = Append("Const64", TextKind.Long, halves);
                    return kind == TextKind.UInt ? Append("CastChecked", kind, [wide]) : wide;
                }
                int low = Part(checked((int)n));
                return kind == TextKind.Bool ? Append("Truth", kind, [low]) : low;
            }
        }
    }
}
