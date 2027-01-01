// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Monad.Computation;

namespace Monad.ModelLanguage;

/// <summary>A checked, closed and profile-representable package. No bindings or code.</summary>
public sealed class CheckedModel
{
    public static int MaxBytes => EntryPackage.MaxBytes;

    // Every canonical JSON activity includes over 100 bytes of fixed member
    // names and framing even before its payload. Bound decompression early,
    // then require the exact same canonical envelope as the deployment reader.
    internal static int MaxSlots => MaxBytes / 100;
    internal static void CheckCount(long slots)
    {
        if (slots > MaxSlots)
            throw new InvalidDataException($"Model expansion needs {slots} slots, beyond the {MaxBytes}-byte JSON envelope.");
    }
    internal ModelTypes Types { get; }
    public ModelProfile Profile => Types.Profile;
    public EntryPackage Package { get; }
    public ImmutableArray<HostRequirement> Imports { get; }

    internal static IEnumerable<NamedPlan> Bodies(EntryPackage package)
    {
        foreach (var entry in package.Definitions) yield return entry;
        if (package.Library is not { } library) yield break;
        foreach (var (name, part) in library.Parts)
        {
            yield return new(name, part.Body);
            foreach (var (step, body) in part.Functions)
                yield return new(name + "." + step, body);
        }
    }

    // Only admit the checked envelope. A bare Plan has no arithmetic contract.
    public CheckedModel(EntryPackage package) : this(package, ModelProfile.CheckedEntries) { }

    public CheckedModel(EntryPackage package, ModelProfile profile)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.UsesForeignFields)
            throw new InvalidDataException("This model profile cannot encode a field owned by a different unit.");
        if (package.Library != null && !profile.SupportsLibrary())
            throw new InvalidDataException("This profile cannot represent a linked scalar library or its pins.");
        if (package.Library == null && profile == ModelProfile.LinkedEntries)
            throw new InvalidDataException("The linked profile requires a scalar library.");
        if (package.UsesCountedRanges != (profile == ModelProfile.StartEntries))
            throw new InvalidDataException("Use the starts profile exactly when the model contains an explicit loop start.");
        if ((package.OperationsVersion == EntryPackage.FoldSchema) != (profile == ModelProfile.FoldEntries))
            throw new InvalidDataException("Use the folds profile exactly when an entry definition contains a fold.");
        if ((package.OperationsVersion == EntryPackage.LengthSchema) != (profile == ModelProfile.LengthEntries))
            throw new InvalidDataException("Use the lengths profile exactly when a retained body checks array length or record readiness.");
        if ((package.OperationsVersion == EntryPackage.TextRangeSchema) != (profile == ModelProfile.RangeEntries))
            throw new InvalidDataException("Use the ranges profile exactly when a retained body contains a text range.");
        if ((package.OperationsVersion == EntryPackage.ColumnsSchema) != (profile == ModelProfile.ColumnEntries))
            throw new InvalidDataException("The columns profile requires a column operation without a text range.");
        if ((package.OperationsVersion == EntryPackage.LinesSchema) != (profile == ModelProfile.LineEntries))
            throw new InvalidDataException("The lines profile requires an immutable lines constant.");
        if ((package.OperationsVersion == EntryPackage.BytesSchema) != (profile == ModelProfile.ByteEntries))
            throw new InvalidDataException("The bytes profile requires an immutable byte constant.");
        if ((package.OperationsVersion == EntryPackage.RecoverySchema) != (profile == ModelProfile.RecoveryEntries))
            throw new InvalidDataException("The recovery profile requires an observation in a retained definition.");
        if ((package.OperationsVersion == EntryPackage.CharacterSchema) != (profile == ModelProfile.CharacterEntries))
            throw new InvalidDataException("The characters profile requires text equality or scalar iteration.");
        if ((package.OperationsVersion == EntryPackage.PrimitiveSchema) != (profile == ModelProfile.PrimitiveEntries))
            throw new InvalidDataException("The primitives profile requires checked primitive values or operations.");
        if ((package.OperationsVersion == EntryPackage.RecordSchema) != (profile == ModelProfile.RecordEntries))
            throw new InvalidDataException("The records profile requires explicit exported record results.");
        if ((package.OperationsVersion == EntryPackage.BlockSchema) != (profile == ModelProfile.BlockEntries))
            throw new InvalidDataException("The blocks profile is required exactly for packages with structured loop steps.");
        if ((package.OperationsVersion == EntryPackage.IterationSchema) != (profile == ModelProfile.LoopEntries))
            throw new InvalidDataException("The loops profile is required exactly for packages with iteration.");
        if ((package.OperationsVersion == EntryPackage.ViewSchema) != (profile == ModelProfile.ViewEntries))
            throw new InvalidDataException("The views profile is required exactly when entry bodies contain local byte views.");
        if ((package.OperationsVersion == EntryPackage.FormatSchema) != (profile == ModelProfile.FormatEntries))
            throw new InvalidDataException("The format profile is required exactly for FormatLong without local entry views.");
        if ((package.OperationsVersion == EntryPackage.TextSchema) != (profile == ModelProfile.TextEntries))
            throw new InvalidDataException("The text profile requires text constants without FormatLong.");
        Package = package;
        Types = new(profile);
        CheckCount(Bodies(package).Sum(body => (long)body.Plan.Steps.Length));
        Types.Collect(package);
        var imports = new Dictionary<string, HostRequirement>(StringComparer.Ordinal);
        foreach (var (name, plan) in Bodies(package))
        {
            foreach (var step in plan.Steps)
            {
                var a = step.Activity;
                Types.Code(a.Type);
                if (a.Form == Form.Argument) continue;
                var op = Vocabulary.Operation(a.Name, profile);
                if (op.Name != "host") continue;
                var contract = new HostRequirement(a.Name,
                    [.. a.Inputs.Select(i => plan.Steps[i - 1].Activity.Type)], a.Type, a.Effect, a.Resource, a.Groups);
                if (a.Resource != null) Resource(a.Resource);
                foreach (var group in a.Groups.AsSpan()) Resource(group);
                if (!imports.TryAdd(a.Name, contract) && !Same(contract, imports[a.Name]))
                    throw new InvalidDataException($"Conflicting package-wide import '{a.Name}'.");
            }
        }
        // Type references in the owned profile can expand into much larger
        // descriptors. A valid artifact must survive the existing JSON reader.
        _ = package.Write();
        Imports = [.. imports.Values.OrderBy(r => r.Name, StringComparer.Ordinal)];
    }

    internal static bool Same(HostRequirement a, HostRequirement b) =>
        a.Name == b.Name && a.Output == b.Output && a.Inputs.AsSpan().SequenceEqual(b.Inputs.AsSpan()) &&
        a.Effect == b.Effect && a.Resource == b.Resource && a.Groups.IsDefault == b.Groups.IsDefault &&
        a.Groups.AsSpan().SequenceEqual(b.Groups.AsSpan());

    private static void Resource(string name)
    {
        if (name.Length is < 1 or > 64 || !(char.IsAsciiLetter(name[0]) || name[0] == '_') ||
            name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new InvalidDataException($"Expected a resource or group identifier of up to 64 characters.");
    }
}

// The table is the experiment's closed vocabulary. The registry owns signatures.
internal sealed record Instruction(string Name, string Spelling, Form Kind = Form.Apply)
{
    internal bool TakesColumnPort => Name is "ColumnCount" or "ColumnGet" or "ColumnAppend" or "ColumnSet";
    internal Instruction WithPort(string port)
    {
        string name = Name + "." + port;
        if (!TakesColumnPort || !ColumnOperation.TryParse(name, out _, out _))
            throw new InvalidDataException("Expected a primitive column element type.");
        return this with { Name = name };
    }

    internal bool Loop => Iteration.IsOperation(Name);
    internal bool Named => Loop || Name is "call" or "host" or "scalar" or "Fold" or "FoldBytes";
    internal string Target(string operation) => Name == "host" ? operation : operation[(Name.Length + 1)..];
}
internal static class Vocabulary
{
    private const int NumericCount = 17, OwnedCount = 62;
    private static readonly Instruction[] Instructions =
    [
        new("Const", "const", Form.Constant), new("Select", "select", Form.Select),
        new("call", "call"), new("host", "invoke"), new("Copy", "copy"),
        new("Add", "add.checked"), new("Sub", "sub.checked"), new("Mul", "mul.checked"),
        new("Widen", "widen"), new("Narrow", "narrow.checked"), new("Require", "require"),
        new("Less", "less"), new("Greater", "greater"), new("AtLeast", "atleast"),
        new("AtMost", "atmost"), new("Truth", "truth"), new("Flag", "flag"),
        // The original profile ends above. The opt-in owned profile also
        // supports the remaining closed operations admitted by EntryRegistry.
        new("Not", "not"), new("Same", "same"), new("Different", "different"),
        new("Nonzero", "nonzero"), new("Const64", "const64"),
        new("Div", "div.checked"), new("Mod", "mod.checked"),
        new("RotateLeft", "rotate.left"), new("RotateRight", "rotate.right"),
        new("Shl", "shl"), new("Shr", "shr"), new("Ushr", "ushr"),
        new("BitAnd", "bit.and"), new("BitOr", "bit.or"), new("BitXor", "bit.xor"),
        new("Byte", "byte.checked"), new("ByteAt", "byte.at"), new("ByteCount", "byte.count"),
        new("ReplaceByte", "byte.replace"), new("ConcatBytes", "bytes.concat"),
        new("Utf8", "utf8"), new("DecodeUtf8", "utf8.decode"), new("Hex", "hex"),
        new("Unhex", "unhex"), new("Base64", "base64"), new("Unbase64", "unbase64"),
        new("CodePoint", "scalar"), new("CodePointAt", "scalar.at"), new("CodePointCount", "scalar.count"),
        new("Length", "utf16.length"), new("Trim", "trim"), new("Concat", "concat"),
        new("ParseInt", "i32.parse"), new("FormatInt", "i32.format"),
        new("SplitLines", "lines.split"), new("TrimLines", "lines.trim"), new("NonEmpty", "lines.nonempty"),
        new("Distinct", "lines.distinct"), new("Sort", "lines.sort"), new("Reverse", "lines.reverse"),
        new("JoinLines", "lines.join"), new("AppendLines", "lines.append"), new("Count", "lines.count"),
        new("Record", "make"), new("Field", "field"),
        // The linked profile keeps scalar calls explicit. Its part bodies
        // still pass ScalarPlan validation independently of the entry bodies.
        new("scalar", "use"), new("Fold", "fold.count"), new("FoldBytes", "fold.bytes"),
        new("Pack", "pack"), new("RecordError", "record.error"), new("RecoverRecord", "record.recover"),
        new("FailureCode", "error"), new("OptionalValue", "optional.value"), new("ValueOrDefault", "value.default"),
        new("Recover", "recover"), new("Slice", "slice"), new("Retain", "retain"),
        new("PublishOption", "publish.option"), new("PublishResult", "publish.result"),
        new("PublishRecord", "publish.record"), new("PublishRecordResult", "publish.record.result"),
        new("Text", "text", Form.Constant),
        new("FormatLong", "i64.format"),
        new("Iterate", "iterate.count"), new("IterateBytes", "iterate.bytes"), new("IterationResult", "iteration.result"),
        new("BlockState", "block.state"), new("BlockField", "block.field"), new("BlockResult", "block.result"),
        new("CastChecked", "cast.checked"), new("ConstU64", "const.u64"), new("FormatPrimitive", "format"),
        new("BitNot", "bit.not"), new("BitAt", "bit.at"), new("BitAtEnd", "bit.at.end"),
        new("WithBit", "bit.with"), new("WithBitEnd", "bit.with.end"),
        new("IterateText", "iterate.text"), new("Bytes", "bytes", Form.Constant),
        new("Lines", "lines", Form.Constant),
        new("ColumnCount", "column.count"), new("ColumnGet", "column.get"),
        new("ColumnAppend", "column.append"), new("ColumnSet", "column.set"),
        new("CodePointRange", "scalar.range"),
        new("CountAppend", "count.append"), new("CountReplace", "count.replace"),
        new("RecordReady", "record.ready"),
        new("IterateRange", "iterate.range")
    ];
    private static readonly Dictionary<string, byte> ByName =
        Instructions.Index().ToDictionary(x => x.Item.Name, x => (byte)x.Index, StringComparer.Ordinal);
    private static readonly Dictionary<string, Instruction> ByText =
        Instructions.ToDictionary(i => i.Spelling, StringComparer.Ordinal);

    internal static byte Id(string operation, ModelProfile profile)
    {
        if (operation.StartsWith("host.", StringComparison.Ordinal)) return ByName["host"];
        if (operation.StartsWith("call.", StringComparison.Ordinal)) return ByName["call"];
        if (operation.StartsWith("Field.", StringComparison.Ordinal)) operation = "Field";
        if (operation.StartsWith("BlockField.", StringComparison.Ordinal)) operation = "BlockField";
        if (profile.SupportsLibrary())
        {
            if (operation.StartsWith("scalar.", StringComparison.Ordinal)) operation = "scalar";
            if (ScalarPlan.FoldName(operation) != null || Iteration.StepName(operation) != null) operation = operation[..operation.IndexOf('.')];
        }
        if (profile.SupportsColumns() && ColumnOperation.TryParse(operation, out var column, out _))
            return ByName[column];
        return ByName.TryGetValue(operation, out var code) && Available(code, profile) && !Instructions[code].TakesColumnPort ? code :
            throw new InvalidDataException($"Unsupported operation '{operation}' in {profile}.");
    }

    private static bool Available(int code, ModelProfile profile) =>
        code >= 0 && code < (profile switch
        {
            ModelProfile.CheckedEntries => NumericCount,
            ModelProfile.OwnedEntries => OwnedCount,
            ModelProfile.LinkedEntries => ByName["Text"],
            ModelProfile.TextEntries => ByName["FormatLong"],
            ModelProfile.FormatEntries or ModelProfile.ViewEntries => ByName["Iterate"],
            ModelProfile.LoopEntries => ByName["BlockState"],
            ModelProfile.BlockEntries or ModelProfile.RecordEntries => ByName["CastChecked"],
            ModelProfile.PrimitiveEntries => ByName["IterateText"],
            ModelProfile.CharacterEntries or ModelProfile.RecoveryEntries => ByName["Bytes"],
            ModelProfile.ByteEntries => ByName["Lines"],
            ModelProfile.LineEntries => ByName["ColumnCount"],
            ModelProfile.ColumnEntries => ByName["CodePointRange"],
            ModelProfile.RangeEntries => ByName["CountAppend"],
            ModelProfile.LengthEntries or ModelProfile.FoldEntries => ByName["IterateRange"],
            ModelProfile.StartEntries => Instructions.Length,
            _ => 0
        });

    internal static Instruction Decode(int code, ModelProfile profile) =>
        Available(code, profile) ? Instructions[code] : throw new InvalidDataException($"Unknown opcode {code}.");

    internal static Instruction Operation(string operation, ModelProfile profile) =>
        Instructions[Id(operation, profile)];

    internal static Instruction Parse(string spelling, ModelTypes types)
    {
        if (ByText.TryGetValue(spelling, out var op) && Available(ByName[op.Name], types.Profile) && !op.TakesColumnPort)
            return op;
        int dot = spelling.LastIndexOf('.');
        if (types.Profile.SupportsColumns() && dot > 0 &&
            ByText.TryGetValue(spelling[..dot], out op) && op.TakesColumnPort)
            return op.WithPort(types.Parse(spelling[(dot + 1)..]));
        throw new InvalidDataException($"Unknown checked operation '{spelling}'.");
    }
}
