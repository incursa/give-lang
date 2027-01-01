// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.Computation;

/// <summary>Pure, checked, typed activities. The envelope fixes arithmetic semantics
/// independently of the host. Validate all operations, including dormant ones.</summary>
public sealed class ScalarPlan
{
    public const string Schema = "give.scalar.v1";
    public const string FoldSchema = "give.scalar.v2";
    public const string ValueSchema = "give.scalar.v3";
    public const string OutcomeSchema = "give.scalar.v4";
    public const string RecordSchema = "give.scalar.v5";
    public const string RecordInputSchema = "give.scalar.v6";
    public const string BooleanSchema = "give.scalar.v7";
    public const string NestedSchema = "give.scalar.v8";
    public const string TextSchema = "give.scalar.v9";
    public const string WideSchema = "give.scalar.wide.v1";
    public const string FormatSchema = "give.scalar.v10";
    public const string IterationSchema = "give.scalar.v11";
    public const string BlockSchema = "give.scalar.v12";
    public const string PrimitiveSchema = "give.scalar.v13";
    public const string CharacterSchema = "give.scalar.v14";
    public const string BytesSchema = "give.scalar.v15";
    public bool HasByteConstants { get; }
    public const string LinesSchema = "give.scalar.v16";
    public bool HasLineConstants { get; }
    public const string CountedRangeSchema = "give.scalar.v20";
    public bool UsesCountedRanges { get; }
    public const string LengthSchema = "give.scalar.v19";
    public bool UsesArrayLengths { get; }
    public const string TextRangeSchema = "give.scalar.v18";
    public bool UsesTextRanges { get; }
    public const string ColumnsSchema = "give.scalar.v17";
    public bool UsesColumns { get; }
    public int ConstantBytes { get; }
    public bool UsesCharacters { get; }
    public bool UsesPrimitives { get; }
    public bool UsesBlocks { get; }

    /// <summary>Private state fields that may be demanded by this loop or
    /// one of its consumers, in declaration order. Includes obligations
    /// from all branches. An ordinary scalar seed has no fields.</summary>
    public ImmutableArray<int> RequiredLoopFields(Plan caller, int slot)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (caller != Body && !Functions.Values.Contains(caller))
            throw new ArgumentException("Expected a body of this scalar plan.", nameof(caller));
        if (slot < 1 || slot > caller.Steps.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));
        var activity = caller.Steps[slot - 1].Activity;
        if (Iteration.StepName(activity.Name) is not { } name)
            throw new ArgumentException("Expected a loop at this slot.", nameof(slot));
        var use = BlockUse.Analyze(caller, activity, Functions[name]);
        return use.Fields.IsDefault ? [] : use.Fields;
    }
    public const int MaxBytes = 16 << 20;
    public const int LegacyMaxBytes = 1 << 20;
    public int TextBytes { get; }
    public bool HasTextConstants { get; }
    public bool UsesIteration { get; }
    public bool HasFoldSteps { get; }
    internal bool UsesLongFormat { get; }
    internal static bool FormatsLong(Plan plan) => plan.Steps.Any(step => step.Activity.Name == "FormatLong");
    public RecordLayout? InputLayout { get; }
    public RecordLayout? OutputLayout { get; }
    private IEnumerable<Step> AllSteps => Body.Steps.Concat(Functions.Values.SelectMany(p => p.Steps));
    public bool UsesWideRecords => InputLayout?.Extended == true || OutputLayout?.Extended == true;
    public string Version => UsesCountedRanges ? CountedRangeSchema : UsesArrayLengths ? LengthSchema : UsesTextRanges ? TextRangeSchema : UsesColumns ? ColumnsSchema : HasLineConstants ? LinesSchema : HasByteConstants ? BytesSchema : UsesCharacters ? CharacterSchema : UsesPrimitives ? PrimitiveSchema : UsesBlocks ? BlockSchema : UsesWideRecords ? WideSchema : UsesIteration ? IterationSchema :
        UsesLongFormat ? FormatSchema : HasTextConstants ? TextSchema :
        InputLayout?.Nested == true || OutputLayout?.Nested == true ? NestedSchema :
        AllSteps.Any(s => s.Activity.Type == "bool" ||
        s.Activity.Type.StartsWith("record.", StringComparison.Ordinal) &&
        RecordLayout.Parse(s.Activity.Type).Leaves.Contains("bool")) ? BooleanSchema : Input?.StartsWith("record.", StringComparison.Ordinal) == true
        ? RecordInputSchema : AllSteps.Any(s => s.Activity.Name is
        "PublishRecord" or "PublishRecordResult" or "RecordError" or "RecoverRecord")
        ? RecordSchema : AllSteps.Any(s => s.Activity.Name is "PublishOption" or "PublishResult" or "OptionalValue")
        ? OutcomeSchema : AllSteps.Any(s =>
        IsState(s.Activity.Type) || s.Activity.Name is "FailureCode" or "ValueOrDefault" or
        "RotateLeft" or "RotateRight" or "ReplaceByte" or "CodePoint" or "CodePointAt" or "CodePointCount")
        ? ValueSchema : Functions.IsEmpty ? Schema : FoldSchema;

    // A legacy fold has an execution cap and a separate helper budget.
    // Ordinary loops use the finite bound and existing plan document capacity.
    public const int MaxIterations = 65536;
    public const int MaxFoldSteps = 16;
    public const int MaxStepFunctions = PlanDocument.MaxExports - 1;
    public ImmutableDictionary<string, Plan> Functions { get; }
    private readonly Lazy<ScalarProof> proof;
    public ScalarProof Proof => proof.Value;
    public Plan Body { get; }
    public string? Input => Body.Steps[0].Activity.Form == Form.Argument ? Body.Steps[0].Activity.Type : null;
    public string Output => Body.Steps[Body.Result - 1].Activity.Type;

    public ScalarPlan(Plan body, ImmutableArray<NamedPlan> functions = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        Body = body;
        proof = new(() => new ScalarProof(this));
        if (Input?.StartsWith("record.", StringComparison.Ordinal) == true)
            InputLayout = RecordLayout.Parse(Input);
        if (Output.StartsWith("record.", StringComparison.Ordinal)) OutputLayout = RecordLayout.Parse(Output);
        if (Output.StartsWith("result.record.", StringComparison.Ordinal)) OutputLayout = RecordLayout.Parse(Output[7..]);
        if (IsState(Input) || IsState(Output)) throw new InvalidDataException("Fold state is internal.");
        if (Input == "view" || Output == "view") throw new InvalidDataException("A view cannot escape its invocation.");
        var steps = ImmutableDictionary.CreateBuilder<string, Plan>(StringComparer.Ordinal);
        int foldSteps = 0;
        foreach (var f in functions.AsSpan())
        {
            if (f?.Plan == null || f.Name is not { Length: > 0 and <= 200 } || f.Name == "main" ||
                !f.Name.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)) || !steps.TryAdd(f.Name, f.Plan))
                throw new InvalidDataException("Expected distinct named step functions.");
            if (!Iteration.IsStep(f.Plan) && ++foldSteps > MaxFoldSteps)
                throw new InvalidDataException("Expected up to 16 distinct fold step functions.");
            if (steps.Count > MaxStepFunctions)
                throw new InvalidDataException("A scalar document holds main and up to 63 step functions.");

        }
        Functions = steps.ToImmutable();
        HasFoldSteps = foldSteps != 0;
        foreach (var step in Functions.Values) Validate(step, stepBody: true);
        UsesCharacters = Iteration.UsesCharacters(body) || Functions.Values.Any(Iteration.UsesCharacters);
        UsesPrimitives = Integral.Uses(body) || Functions.Values.Any(Integral.Uses) ||
            InputLayout?.Leaves.Any(Integral.Extended) == true || OutputLayout?.Leaves.Any(Integral.Extended) == true;
        UsesBlocks = Iteration.UsesBlocks(body) || Functions.Values.Any(Iteration.UsesBlocks);
        HasByteConstants = body.HasByteConstants || Functions.Values.Any(p => p.HasByteConstants);
        UsesCountedRanges = Iteration.UsesRanges(body) || Functions.Values.Any(Iteration.UsesRanges);
        UsesArrayLengths = body.UsesArrayLengths || Functions.Values.Any(p => p.UsesArrayLengths);
        UsesTextRanges = body.UsesTextRanges || Functions.Values.Any(p => p.UsesTextRanges);
        UsesColumns = body.UsesColumns || Functions.Values.Any(p => p.UsesColumns);
        HasLineConstants = body.HasLineConstants || Functions.Values.Any(p => p.HasLineConstants);
        HasTextConstants = body.HasTextConstants || Functions.Values.Any(p => p.HasTextConstants);
        UsesIteration = Iteration.Uses(body);
        UsesLongFormat = FormatsLong(body) || Functions.Values.Any(FormatsLong);
        TextBytes = TextConstants.Total(body.TextBytes + Functions.Values.Sum(p => (long)p.TextBytes));
        ConstantBytes = ByteConstant.Total(body.ConstantBytes + Functions.Values.Sum(p => (long)p.ConstantBytes));
        Validate(body, stepBody: false);
        // Every reference is typed before reachability, including dormant
        // bodies. Step names are unique and the document has at most 63.
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        Visit(body);
        if (Functions.Count != finished.Count) throw new InvalidDataException("Unused step function.");

        void Visit(Plan plan)
        {
            foreach (var step in plan.Steps)
            {
                var op = step.Activity.Name;
                string? target = FoldName(op) ?? Iteration.StepName(op);
                if (target == null || finished.Contains(target)) continue;
                if (!active.Add(target)) throw new InvalidDataException("Cyclic iteration steps.");
                Visit(Functions[target]);
                active.Remove(target);
                finished.Add(target);
            }
        }
    }

    public static string? FoldName(string name) =>
        name.StartsWith("Fold.", StringComparison.Ordinal) ? name[5..] :
        name.StartsWith("FoldBytes.", StringComparison.Ordinal) ? name[10..] : null;

    // Product layout is structural after nominal identity has been checked by
    // the binder. No host types, constructors or field names are resolved here.
    internal static bool IsScalar(string type) => Integral.Extended(type) || type is "bool" or "int" or "long" or "text" or "bytes" or "lines";
    private static bool IsState(string? type) => type is { Length: <= 453 } &&
        type.StartsWith("state.", StringComparison.Ordinal) &&
        type[6..].Split('.') is { Length: >= 1 and <= 64 } fields && fields.All(IsScalar);

    private bool ValidPublication(Activity a, string[] inputs)
    {
        if (OutputLayout == null) return false;
        if (a.Name == "PublishRecord") return a.Type == OutputLayout.Descriptor && inputs.SequenceEqual(OutputLayout.Leaves);
        return inputs is ["int", ..] && a.Type == "result." + OutputLayout.Descriptor &&
            inputs.Skip(1).SequenceEqual(OutputLayout.Leaves);
    }

    private static bool FieldMatches(string name, string result, string[] fields) =>
        int.TryParse(name.AsSpan(6), out int index) && index >= 0 && index < fields.Length &&
        name == "Field." + index && fields[index] == result;

    private void Validate(Plan body, bool stepBody)
    {
        body.RequireStandalone();
        if (body.UninterpretedOperations) throw new InvalidDataException("A generic operation name is not a scalar intrinsic.");
        string Type(int id) => body.Steps[id - 1].Activity.Type;
        bool iteration = stepBody && Iteration.IsStep(body);
        string[]? incoming = null;
        foreach (var step in body.Steps)
        {
            var a = step.Activity;
            var inputs = a.Inputs.Select(Type).ToArray();
            if (a.Name is "IterationResult" or "BlockResult")
            {
                if (!iteration || !Iteration.ValidResult(body, a, inputs))
                    throw new InvalidDataException("Expected a terminal iteration result with stop and next state.");
                continue;
            }
            if (a.Form == Form.Argument && a.Type.StartsWith("record.", StringComparison.Ordinal))
            {
                if (stepBody || a.Id != 1 || a.Name != "Parameter" || a.Id == body.Result)
                    throw new InvalidDataException("Expected one record parameter, projected before use.");
                incoming = [.. InputLayout!.Leaves];
                continue;
            }
            if (a.Name is "PublishRecord" or "PublishRecordResult")
            {
                if (stepBody || a.Id != body.Result || a.Form != Form.Apply || a.Effect != Effect.Pure ||
                    body.Steps.Any(s => s.Activity.Inputs.Contains(a.Id)) || !ValidPublication(a, inputs))
                    throw new InvalidDataException("Expected a terminal owned record.");
                continue;
            }
            if (a.Name is "PublishResult" or "PublishOption")
            {
                string prefix = a.Name == "PublishResult" ? "result." : "option.";
                if (stepBody || a.Id != body.Result || a.Form != Form.Apply || a.Effect != Effect.Pure ||
                    inputs is not ["int", var payload] || !IsScalar(payload) || a.Type != prefix + payload ||
                    body.Steps.Any(s => s.Activity.Inputs.Contains(a.Id)))
                    throw new InvalidDataException("Expected a terminal result or option.");
                continue;
            }
            if (a.Name == "BlockState" || a.Name.StartsWith("BlockField.", StringComparison.Ordinal))
            {
                if (!Iteration.StateOperation(a, inputs) || a.Guards.Any(g => Type(Math.Abs(g)) != "int") ||
                    a.Name == "BlockState" && a.Id == body.Result)
                    throw new InvalidDataException("Invalid loop state or field.");
                continue;
            }
            bool locals = Iteration.Locals(a.Type);
            bool ok = (IsScalar(a.Type) || a.Type == "view" || IsState(a.Type) ||
                    locals && a.Id != body.Result && (a.Form == Form.Argument && a.Id == 1 && iteration && Iteration.IsBlock(body) ||
                        Iteration.StepName(a.Name) != null)) &&
                a.Effect == Effect.Pure && a.Guards.All(g => Type(Math.Abs(g)) == "int") &&
                a.Form switch
                {
                    Form.Argument => a.Name == "Parameter" && (iteration || a.Id <= (stepBody ? 2 : 1)),
                    Form.Constant => Integral.ValidConstant(a),
                    Form.Select => a.Name == "Select" && inputs[0] == "int",
                    Form.Apply when Iteration.StepName(a.Name) is { } target =>
                        (!stepBody || Iteration.IsBlock(body)) && Functions.TryGetValue(target, out var stepPlan) &&
                        Iteration.Matches(a, inputs, stepPlan),
                    Form.Apply when FoldName(a.Name) is { } name =>
                        (!stepBody || Iteration.IsBlock(body)) && Functions.TryGetValue(name, out var fn) && !Iteration.IsStep(fn) &&
                        (IsScalar(a.Type) && a.Type != "lines" || IsState(a.Type)) &&
                        inputs is [var src, var seed] && seed == a.Type &&
                        src == (a.Name.StartsWith("Fold.", StringComparison.Ordinal) ? "int" : "bytes") &&
                        fn.Steps.Length >= 2 && fn.Steps[1].Activity is { Form: Form.Argument, Type: "int" } &&
                        fn.Steps[0].Activity.Type == seed && fn.Steps[fn.Result - 1].Activity.Type == seed,
                    Form.Apply when incoming != null && a.Inputs is [1] &&
                        a.Name.StartsWith("Field.", StringComparison.Ordinal) => FieldMatches(a.Name, a.Type, incoming),
                    Form.Apply => Valid(a.Name, a.Type, inputs),
                    _ => false
                };
            if (!ok) throw new InvalidDataException($"Invalid checked scalar operation at slot {a.Id}.");
        }
    }

    internal static bool Valid(string name, string result, string[] args) => name switch
    {
        "Truth" => result == "bool" && args is ["int"],
        "Flag" => result == "int" && args is ["bool"],
        "Not" => result == "bool" && args is ["bool"],
        "RecordError" => result == "int" && args is [var state] && IsState(state),
        "RecoverRecord" => IsState(result) && args is [var first, var second] && result == first && result == second,
        "Pack" => IsState(result) && args.SequenceEqual(result[6..].Split('.')),
        _ when name.StartsWith("Field.", StringComparison.Ordinal) => args is [var product] && IsState(product)
            && FieldMatches(name, result, product[6..].Split('.')),
        "FailureCode" => result == "int" && args is [var attempted] && IsScalar(attempted),
        "OptionalValue" => IsScalar(result) && args is ["int", var payload] && payload == result,
        "ValueOrDefault" => IsScalar(result) && args is [var sourceType] && sourceType == result,
        "ReplaceByte" => result == "bytes" && args is ["bytes", "int", "int"],
        "CodePoint" => result == "text" && args is ["int"],
        "CodePointAt" => result == "int" && args is ["text", "int"],
        "CodePointCount" => result == "int" && args is ["text"],
        "CountAppend" or "CountReplace" => result == "int" && args is ["int", "int"],
        "CodePointRange" => result == "text" && args is ["text", "int", "int"],
        "Copy" => args is [var x] && result == x,
        "Require" => !IsState(result) && args is ["int", var value] && result == value,
        "Recover" => !IsState(result) && args is [var attempt, var fallback] && result == attempt && result == fallback,
        "Const64" => result == "long" && args is ["int", "int"],
        "Widen" => result == "long" && args is ["int"],
        "Nonzero" or "Narrow" => result == "int" && args is ["long"],
        "Utf8" or "Unhex" or "Unbase64" => result == "bytes" && args is ["text"],
        "DecodeUtf8" or "Hex" or "Base64" => result == "text" && args is ["bytes"],
        "SplitLines" => result == "lines" && args is ["text"],
        "TrimLines" or "NonEmpty" or "Distinct" or "Sort" or "Reverse" => result == "lines" && args is ["lines"],
        "JoinLines" => result == "text" && args is ["lines"],
        "Trim" => result == "text" && args is ["text"],
        "Same" or "Different" when args is ["text", "text"] => result == "bool",
        "Concat" => result == "text" && args is ["text", "text"],
        "ConcatBytes" => result == "bytes" && args is ["bytes", "bytes"],
        "AppendLines" => result == "lines" && args is ["lines", "lines"],
        "Count" => result == "int" && args is ["lines"],
        "ByteCount" => result == "int" && args is ["bytes" or "view"],
        "ByteAt" => result == "int" && args is ["bytes" or "view", "int"],
        "Byte" => result == "bytes" && args is ["int"],
        "Slice" => result == "view" && args is ["bytes" or "view", "int", "int"],
        "Retain" => result == "bytes" && args is ["view"],
        "Length" or "ParseInt" => result == "int" && args is ["text"],
        "FormatInt" => result == "text" && args is ["int"],
        "FormatLong" => result == "text" && args is ["long"],
        _ => Integral.Valid(name, result, args) || ColumnOperation.Valid(name, result, args)
    };

    private sealed record Document(string Schema, JsonElement Body);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public string Write()
    {
        var exports = Functions.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new NamedPlan(x.Key, x.Value));
        var body = JsonElement.Parse(PlanDocument.Write([new("main", Body), .. exports]));
        var json = JsonSerializer.Serialize(new Document(Version, body), Json);
        CheckSize(Encoding.UTF8.GetByteCount(json), Version);
        return json;
    }

    private static void CheckSize(int count, string schema)
    {
        if (count > MaxBytes) throw new InvalidDataException("Scalar document exceeds 16 MiB.");
        if (schema is not (TextSchema or FormatSchema or IterationSchema or BlockSchema or PrimitiveSchema or CharacterSchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema or CountedRangeSchema or WideSchema) && count > LegacyMaxBytes)
            throw new InvalidDataException("Scalar document exceeds 1 MiB.");
    }

    public static ScalarPlan Read(ReadOnlySpan<byte> bytes)
    {
        CheckSize(bytes.Length, TextSchema);
        PlanDocument.CheckEncoding(bytes);
        try
        {
            if (JsonSerializer.Deserialize<Document>(bytes, Json) is not { Schema: Schema or FoldSchema or ValueSchema or OutcomeSchema or RecordSchema or RecordInputSchema or BooleanSchema or NestedSchema or TextSchema or FormatSchema or IterationSchema or BlockSchema or PrimitiveSchema or CharacterSchema or BytesSchema or LinesSchema or ColumnsSchema or TextRangeSchema or LengthSchema or CountedRangeSchema or WideSchema, Body.ValueKind: JsonValueKind.Object } doc)
                throw new InvalidDataException($"Expected a checked scalar document with {Schema} through {CountedRangeSchema} or {WideSchema}.");
            CheckSize(bytes.Length, doc.Schema);
            var exports = PlanDocument.Read(Encoding.UTF8.GetBytes(doc.Body.GetRawText()));
            if (exports is not [{ Name: "main" } entry, ..] ||
                !JsonElement.DeepEquals(doc.Body, JsonElement.Parse(PlanDocument.Write(exports))))
                throw new InvalidDataException("Expected one explicit main graph.");
            var plan = new ScalarPlan(entry.Plan, exports.RemoveAt(0));
            if (plan.Version != doc.Schema) throw new InvalidDataException("Scalar version does not match its operations.");
            return plan;
        }
        catch (JsonException e) { throw new InvalidDataException("Malformed scalar document.", e); }
    }
}
