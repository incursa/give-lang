// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Monad.Computation;

namespace Monad.MapExecution;

/// <summary>Identifies the public Give declaration represented by a CLR record.</summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
public sealed class GiveRecordAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>One pure Give function bound from source and checked modules.
/// Arrays and records are detached at entry and on successful publication.</summary>
public sealed class GiveComponent<TInput, TOutput>
{
    private readonly EntryRunner method;
    private readonly ComponentReduction? reduction;
    private readonly ComponentMapping input, output;
    private readonly Dictionary<ComponentType, EntryRunner[]> validators = [];
    public string Name { get; }
    public ComponentType Input => input.Shape;
    public ComponentType Output => output.Shape;
    /// <summary>A proof valid for every legal input, if available.</summary>
    public GroupedRows? Reduction => reduction?.Analysis.Unconditional;
    /// <summary>A runtime decision can use the current row count and the
    /// complete range of each unmasked integer read in this invocation.</summary>
    public bool RequiresRowBounds => reduction != null && Reduction == null;
    public System.Collections.Immutable.ImmutableArray<int> RequiredBounds =>
        reduction?.Analysis.RequiredBounds ?? [];
    public string? ReductionRefusal { get; }

    [RequiresUnreferencedCode(ComponentMapping.Reflection)]
    internal GiveComponent(string name, EntryRegistry registry, ComponentType argument, ComponentType result,
        bool byName)
    {
        Name = name;
        var entry = registry.Analyze(name);
        if (entry.Inputs is not [var port] || port != argument.Port || entry.Output != result.Port)
            throw new InvalidDataException("The component signature and retained plan disagree.");
        method = EntryRunner.ForComponent(registry, entry);
        input = ComponentMapping.Bind(argument, byName ? argument.DataType : typeof(TInput));
        output = ComponentMapping.Bind(result, byName ? result.DataType : typeof(TOutput));
        if (argument.Element is { Scalar: false } row && result.Element is { Scalar: false, NeedsChecks: false } totals &&
            !row.Types().Any(t => t.IsUnion) && !totals.Types().Any(t => t.IsUnion))
        {
            try
            {
                reduction = new(new(entry, RecordLayout.Ports(row.Port).First().Layout,
                    RecordLayout.Ports(totals.Port).First().Layout));
            }
            catch (InvalidDataException error) { ReductionRefusal = error.Message; }
        }
        foreach (var type in argument.Types())
        {
            if (type.Validators.IsEmpty) continue;
            validators[type] = [.. type.Validators.Select(check =>
            {
                var target = registry.Analyze(check);
                if (target.Output is not ("int" or "bool") ||
                    !target.Inputs.SequenceEqual(type.Fields.Select(f => f.Type.Port)))
                    throw new InvalidDataException($"Unexpected component validator '{check}'.");
                return EntryRunner.ForComponent(registry, target);
            })];
        }
    }

    public TOutput Run(TInput value, CancellationToken token = default, IterationOptions? iterations = null,
        int? callLimit = null) => Run(value, out _, token: token, iterations: iterations, callLimit: callLimit);

    /// <summary>Run with up to four workers including the calling thread.
    /// Explicit call or visit policy always uses the original scheduler.</summary>
    public TOutput Run(TInput value, out ComponentRun report, int maxWorkers = 2,
        CancellationToken token = default, IterationOptions? iterations = null, int? callLimit = null)
    {
        if (maxWorkers is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(maxWorkers));
        return Invoke(value, token, iterations, callLimit, false, maxWorkers, out report);
    }

    /// <summary>Opt into a grouped device for this invocation. Automatic
    /// mode keeps an ordinary execution path for unsupported shapes, host
    /// policies and device outages. Compare verifies the whole result.</summary>
    public TOutput RunWithDevice(TInput value, GroupedDevice device, GroupedDeviceMode mode,
        out ComponentRun report, int maxWorkers = 2, CancellationToken token = default,
        IterationOptions? iterations = null, int? callLimit = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (maxWorkers is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(maxWorkers));
        token.ThrowIfCancellationRequested();
        if (mode != GroupedDeviceMode.Automatic && (reduction == null || iterations != null || callLimit != null))
            throw new NotSupportedException(ReductionRefusal ?? "This component or execution policy requires the normal scheduler.");
        return Invoke(value, token, iterations, callLimit, false, maxWorkers, out report, device, mode);
    }

    /// <summary>Measure repeated safe reductions on an optional device.
    /// Keep the runner for a series of batches. Its history belongs only
    /// to this component. The caller owns the device and any native session.</summary>
    public BatchRunner CreateBatchRunner(GroupedDevice device, int maxWorkers = 2) =>
        new(this, device, maxWorkers, TimeProvider.System);

    /// <summary>One stream of batches. Different streams can run concurrently
    /// with independent devices. A concurrent call on this stream is refused.</summary>
    public sealed class BatchRunner
    {
        private readonly GiveComponent<TInput, TOutput> owner;
        private readonly GroupedDevice device;
        private readonly GroupedPlacement policy;
        private readonly int maxWorkers;
        private int active;

        internal BatchRunner(GiveComponent<TInput, TOutput> owner, GroupedDevice device, int maxWorkers, TimeProvider clock)
        {
            ArgumentNullException.ThrowIfNull(device);
            if (maxWorkers is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(maxWorkers));
            this.owner = owner;
            this.device = device;
            this.maxWorkers = maxWorkers;
            policy = new(clock);
        }

        public TOutput Run(TInput value, out ComponentRun report, CancellationToken token = default,
            IterationOptions? iterations = null, int? callLimit = null)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref active, 1) != 0)
                throw new InvalidOperationException("A batch is already running on this stream.");
            try
            {
                policy.Check();
                return owner.Invoke(value, token, iterations, callLimit, false, maxWorkers, out report,
                    device, GroupedDeviceMode.Automatic, policy);
            }
            catch
            {
                policy.Invalidate();
                throw;
            }
            finally { Volatile.Write(ref active, 0); }
        }
    }

    public TOutput RunPrepared(TInput value, CancellationToken token = default, IterationOptions? iterations = null,
        int? callLimit = null) => Invoke(value, token, iterations, callLimit, false, 0, out _);

    public TOutput RunChecked(TInput value, CancellationToken token = default, IterationOptions? iterations = null,
        int? callLimit = null) => Invoke(value, token, iterations, callLimit, true, 0, out _);

    /// <summary>Classify failures inside Give, including record validators.
    /// Input shape, observer, budget and publication failures still throw.
    /// An optional host limit counts each returned record, array, scalar,
    /// line, byte and UTF-16 code unit, including repeated child values.</summary>
    public ScalarResult<TOutput> TryRun(TInput value, bool fullyChecked = false,
        CancellationToken token = default, IterationOptions? iterations = null, int? callLimit = null,
        long? outputLimit = null)
    {
        if (outputLimit < 0) throw new ArgumentOutOfRangeException(nameof(outputLimit));
        var request = Begin(value, token, iterations, callLimit, fullyChecked, out object snapshot);
        object product;
        try
        {
            Validate(input.Shape, snapshot, request);
            product = request.Invoke(method, [snapshot]);
        }
        catch (Exception error) when (!request.Session.IsObserverFault(error) &&
            ScalarRunner.Classify(error) is { } failure)
        {
            token.ThrowIfCancellationRequested();
            return new ScalarResult<TOutput>.Failure(failure);
        }
        return new ScalarResult<TOutput>.Success(Publish(product, request, outputLimit));
    }

    private EntryRunner.ComponentExecution Begin(TInput value, CancellationToken token, IterationOptions? iterations,
        int? callLimit, bool reference, out object snapshot)
    {
        token.ThrowIfCancellationRequested();
        var request = new EntryRunner.ComponentExecution(reference, token, iterations, callLimit);
        // Detach the entire input before a validator, observer or worker
        // can run. A later edit by a host cannot change this invocation.
        snapshot = input.Receive(value, token);
        return request;
    }

    private TOutput Invoke(TInput value, CancellationToken token, IterationOptions? iterations, int? callLimit,
        bool reference, int workers, out ComponentRun report, GroupedDevice? device = null,
        GroupedDeviceMode mode = GroupedDeviceMode.Automatic, GroupedPlacement? policy = null)
    {
        var request = Begin(value, token, iterations, callLimit, reference, out object snapshot);
        Validate(input.Shape, snapshot, request);
        object product;
        string? reason = null;
        ComponentType.Rows? rows = null;
        GroupedRows? proof = null;
        if (workers > 0 && reduction != null && iterations == null && callLimit == null)
        {
            rows = new(input.Shape, (ComponentRow)snapshot, request.Session);
            proof = reduction.Analysis.ForRows(rows.Count, rows.Columns, token, out reason);
        }
        if (proof != null)
            product = reduction!.Run(proof, rows!, output.Shape, workers, token, device, mode, out report, policy);
        else
        {
            policy?.Invalidate();
            if (device != null && mode != GroupedDeviceMode.Automatic)
                throw new NotSupportedException($"Grouped dispatch refused for this input ({reason}).");
            product = request.Invoke(method, [snapshot]);
            report = new(reference ? "checked" : "prepared", 0, 0, 0) { Reason = reason };
        }
        return Publish(product, request);
    }

    private TOutput Publish(object product, EntryRunner.ComponentExecution request, long? limit = null)
    {
        long remaining = limit ?? long.MaxValue;
        var result = (TOutput)output.Publish(product, request.Session, ref remaining);
        request.Session.Token.ThrowIfCancellationRequested();
        return result;
    }

    private void Validate(ComponentType shape, object value, EntryRunner.ComponentExecution request)
    {
        if (!shape.NeedsChecks) return;
        request.Session.Check();
        var row = (ComponentRow)value;
        if (shape.Element is { } child)
        {
            var rows = new ComponentType.Rows(shape, row, request.Session);
            for (int i = 0; i < rows.Count; i++) Validate(child, rows.At(i), request);
            return;
        }
        var selected = shape.IsUnion ? shape.Selected(row) : null;
        var fields = selected?.Fields ?? shape.Fields;
        int offset = selected?.Offset ?? 0;
        for (int i = 0; i < fields.Length; i++)
            Validate(fields[i].Type, row.Fields[offset + i], request);
        if (validators.TryGetValue(shape, out var checks))
            foreach (var check in checks)
                if (request.Invoke(check, row.Fields, validator: true) is false or 0)
                    throw new ContractException();
    }
}

// CLR code opts in with one nominal declaration per record. Never infer a
// type by layout alone. A host supplies ordinary data objects, never type
// names or plans in an invocation. Reflection is limited to the bound types.
internal sealed class ComponentMapping
{
    internal const string Reflection = "Keep the public record properties and positional constructors of all component types.";
    internal ComponentType Shape { get; }
    private readonly Type type;
    private ComponentMapping? element;
    private ConstructorInfo? constructor;
    private ComponentMapping[]? named;
    private (PropertyInfo Property, ComponentMapping Child)[] fields = [];

    private ComponentMapping(ComponentType shape, Type type) => (Shape, this.type) = (shape, type);

    private static Type LeafType(string port) => port switch
    {
        "text" => typeof(string), "bytes" => typeof(byte[]), "lines" => typeof(string[]),
        "bool" => typeof(bool), _ => Integral.HostType(port)
    };

    internal static Type HostType(ComponentType part) => part.Element is { } element
        ? HostType(element).MakeArrayType() : part.Scalar ? LeafType(part.Port) :
            part.IsUnion ? typeof(PublishedCase) : typeof(PublishedRecord);

    [RequiresUnreferencedCode(Reflection)]
    internal static ComponentMapping Bind(ComponentType shape, Type type)
    {
        var seen = new Dictionary<(ComponentType, Type), ComponentMapping>();
        return Visit(shape, type);

        ComponentMapping Visit(ComponentType part, Type target)
        {
            if (seen.TryGetValue((part, target), out var saved)) return saved;
            var binding = new ComponentMapping(part, target);
            seen.Add((part, target), binding);
            InvalidDataException Mismatch() =>
                new($"Expected CLR type '{target}' to match Give '{part.Name}' and its fields in declaration order.");
            if (part.Scalar)
            {
                if (target != LeafType(part.Port)) throw Mismatch();
            }
            else if (part.Element is { } child)
            {
                if (!target.IsSZArray) throw Mismatch();
                binding.element = Visit(child, target.GetElementType()!);
            }
            else if (part.IsUnion)
            {
                if (target != typeof(PublishedCase)) throw Mismatch();
                binding.named = [.. part.Storage.Select(f => Visit(f.Type, HostType(f.Type)))];
            }
            else if (target == typeof(PublishedRecord))
            {
                // A dynamic client can discover the exact public signature
                // after binding. Fields still have their declared CLR types.
                binding.named = [.. part.Fields.Select(f => Visit(f.Type, HostType(f.Type)))];
            }
            else
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
                if (target.IsAbstract || target.GetCustomAttribute<GiveRecordAttribute>()?.Name != part.Name ||
                    target.GetConstructors(flags) is not [var ctor] ||
                    target.GetFields(flags).Length != 0) throw Mismatch();
                var parameters = ctor.GetParameters();
                var properties = target.GetProperties(flags);
                if (properties.Length != part.Fields.Length || parameters.Length != part.Fields.Length)
                    throw Mismatch();
                binding.constructor = ctor;
                binding.fields = new (PropertyInfo, ComponentMapping)[properties.Length];
                var used = new HashSet<PropertyInfo>();
                for (int i = 0; i < parameters.Length; i++)
                {
                    var (name, fieldType) = part.Fields[i];
                    // F# emits camel-case constructor parameters for
                    // Pascal-case properties. Only the initial may differ.
                    bool Matches(string? label) => label != null && label.Length == name.Length &&
                        char.ToUpperInvariant(label[0]) == char.ToUpperInvariant(name[0]) &&
                        label.AsSpan(1).SequenceEqual(name.AsSpan(1));
                    if (!Matches(parameters[i].Name) ||
                        properties.Where(p => Matches(p.Name)).ToArray() is not [var property] ||
                        property.PropertyType != parameters[i].ParameterType ||
                        property.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0 ||
                        !used.Add(property)) throw Mismatch();
                    binding.fields[i] = (property, Visit(fieldType, property.PropertyType));
                }
            }
            return binding;
        }
    }

    internal object Receive(object? value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (value == null || value.GetType() != type)
            throw new InvalidDataException($"Expected a non-null '{Shape.Name}' of the bound type.");
        if (Shape.Scalar) return ScalarRunner.OwnedArgument(Shape.Port, value);
        if (element != null)
        {
            var array = (Array)value;
            return Shape.Build(array.Length, i => element.Receive(array.GetValue(i), token), token);
        }
        if (named != null)
        {
            ComponentAlternative? selected = null;
            IReadOnlyDictionary<string, object> values;
            if (Shape.IsUnion)
            {
                var option = (PublishedCase)value;
                if (option.Type != Shape.Name || Shape.Cases.FirstOrDefault(c => c.Name == option.Case) is not { } found)
                    throw new InvalidDataException($"Expected an alternative of '{Shape.Name}'.");
                selected = found;
                values = option.Fields;
            }
            else
            {
                var record = (PublishedRecord)value;
                if (record.Type != Shape.Name) throw new InvalidDataException($"Expected a '{Shape.Name}' record.");
                values = record.Fields;
            }
            var visible = selected?.Fields ?? Shape.Fields;
            if (values == null || values.Count != visible.Length)
                throw new InvalidDataException($"Expected the public fields of '{Shape.Name}'.");
            // Do not trust an arbitrary host dictionary's key comparer,
            // order or ability to report missing and repeated names.
            var input = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (label, cell) in values)
                if (label == null || input.Count == visible.Length || !input.TryAdd(label, cell))
                    throw new InvalidDataException("Unexpected or repeated component field.");
            var cells = Shape.NewFields();
            int offset = selected?.Offset ?? 0;
            if (selected != null) cells[0] = selected.Index;
            for (int i = 0; i < visible.Length; i++)
                cells[offset + i] = named[offset + i].Receive(input.GetValueOrDefault(visible[i].Name), token);
            return new ComponentRow(cells);
        }
        var data = new object[fields.Length];
        for (int i = 0; i < fields.Length; i++)
            data[i] = fields[i].Child.Receive(fields[i].Property.GetValue(value), token);
        return new ComponentRow(data);
    }

    internal object Publish(object value, IterationSession session, ref long remaining)
    {
        session.Check();
        if (remaining-- == 0) throw TooLarge();
        if (Shape.Scalar)
        {
            remaining -= value switch
            {
                string s => s.Length,
                byte[] data => data.Length,
                string[] lines => lines.Sum(line => 1L + line.Length),
                _ => 0
            };
            if (remaining < 0) throw TooLarge();
            return ScalarRunner.OwnedArgument(Shape.Port, value);
        }
        var product = (ComponentRow)value;
        if (element != null)
        {
            var rows = new ComponentType.Rows(Shape, product, session);
            if (rows.Count > remaining) throw TooLarge();
            var output = Array.CreateInstance(element.type, rows.Count);
            for (int i = 0; i < rows.Count; i++)
                output.SetValue(element.Publish(rows.At(i), session, ref remaining), i);
            return output;
        }
        if (named != null)
        {
            var selected = Shape.IsUnion ? Shape.Selected(product) : null;
            var visible = selected?.Fields ?? Shape.Fields;
            int offset = selected?.Offset ?? 0;
            var values = new Dictionary<string, object>(visible.Length, StringComparer.Ordinal);
            for (int i = 0; i < visible.Length; i++)
                values.Add(visible[i].Name, named[offset + i].Publish(product.Fields[offset + i], session, ref remaining));
            return selected == null ? new PublishedRecord(Shape.Name, values.AsReadOnly()) :
                new PublishedCase(Shape.Name, selected.Name, values.AsReadOnly());
        }
        var arguments = new object[fields.Length];
        for (int i = 0; i < fields.Length; i++)
            arguments[i] = fields[i].Child.Publish(product.Fields[i], session, ref remaining);
        return constructor!.Invoke(arguments);

        static InvalidDataException TooLarge() => new("Component result exceeds the host output limit.");
    }
}
