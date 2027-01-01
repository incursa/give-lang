// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;

namespace Monad.Compiler;

public sealed partial class GiveModule
{
    // A new source feature is independent of the existing storage,
    // dependency, equality and binding rules. Keep the exact original
    // profile and require the complete feature list to match the source.
    private const string FeatureSchema = "give.module.v49";
    // Keep this order stable. The reader and writer share the same list.
    private static readonly (SourceFeatures Flag, string Name)[] FeatureOrder =
    [
        (SourceFeatures.Statements, "genericStatements"),
        (SourceFeatures.Ranges, "countedStart"),
        (SourceFeatures.Unions, "closedUnions"),
        (SourceFeatures.Cursors, "cursorLoops"),
        (SourceFeatures.PrivateTemplates, "privateTemplates"),
        (SourceFeatures.CollectionKeys, "collectionKeys"),
        (SourceFeatures.ScalarHelpers, "scalarHelpers"),
        (SourceFeatures.FixedWords, "fixedWords"),
        (SourceFeatures.PrivateCollections, "privateCollections"),
        (SourceFeatures.TailCalls, "boundedTailCalls")
    ];
    [Flags]
    private enum SourceFeatures
    {
        None = 0, Statements = 1, Ranges = 2, Unions = 4, Cursors = 8,
        PrivateTemplates = 16, CollectionKeys = 32, ScalarHelpers = 64, FixedWords = 128, PrivateCollections = 256,
        TailCalls = 512
    }
    private const string FeatureMismatch = "GV2133: The module's source features do not match its declarations.";

    private static SourceFeatures Features(CompilationUnitSyntax root) =>
        (root.UsesGenericStatements ? SourceFeatures.Statements : 0) |
        (root.UsesCountedStart ? SourceFeatures.Ranges : 0) |
        (root.UsesUnions ? SourceFeatures.Unions : 0) |
        (root.UsesCursorLoops ? SourceFeatures.Cursors : 0) |
        (root.UsesBoundedTailCalls ? SourceFeatures.TailCalls : 0) |
        (UsesFixedWords(root) ? SourceFeatures.FixedWords : 0);

    private static bool UsesFixedWords(CompilationUnitSyntax root)
    {
        // Include dormant declarations. An ordinary application closing
        // a template at a word type has always been valid.
        static bool Pair(string? args)
        {
            if (args == null || args.IndexOf(',') is not > 0) return false;
            int i = args.IndexOf(',');
            return DataCompiler.FixedWord(args[..i]) || DataCompiler.FixedWord(args[(i + 1)..]);
        }
        static bool Port(SyntaxToken? token)
        {
            if (token == null) return false;
            string type = token.Text;
            int start = type.IndexOf('<'), end = type.LastIndexOf('>');
            return DataCompiler.FixedWord(type) || start > 0 && end > start && Pair(type[(start + 1)..end]);
        }
        return root.Types.Any(t => t.TypeParameter != null && t.Fields.Any(m => Port(m.Type))) ||
            root.Functions.Any(f => f.TypeParameter != null &&
                (Port(f.ReturnType) || f.ParameterTypes.Any(Port) ||
                 f.DescendantNodes().OfType<InvocationSyntax>().Any(c => Pair(c.TypeArgument?.Text))));
    }

    private static SourceFeatures Features(IEnumerable<GiveUnit> units)
    {
        var features = SourceFeatures.None;
        bool equality = false, arrays = false;
        foreach (var unit in units)
        {
            features |= Features(unit.Root);
            if (unit.HasPrivateTemplates) features |= SourceFeatures.PrivateTemplates;
            if (unit.HasScalarHelpers)
            {
                features |= SourceFeatures.ScalarHelpers;
                if (unit.Root.Functions.Any(f => f.TypeParameter == null &&
                    (DataCompiler.FixedWord(f.ReturnType?.Text) ||
                     f.ParameterTypes.Any(p => DataCompiler.FixedWord(p.Text)))))
                    features |= SourceFeatures.FixedWords;
            }
            equality |= unit.Root.UsesFieldEquality;
            arrays |= unit.HasArrayPorts;
        }
        // Without a port in this namespace the ordinary key schema still
        // applies, even when the namespace imports a collection template.
        return equality && arrays ? features | SourceFeatures.CollectionKeys : features;
    }

    private static SourceFeatures ReadFeatures(JsonElement doc)
    {
        if (!doc.GetProperty("schema").ValueEquals(FeatureSchema)) return SourceFeatures.None;
        if (!doc.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array ||
            features.GetArrayLength() < 1 || features.GetArrayLength() > FeatureOrder.Length)
            throw new InvalidDataException(FeatureMismatch);
        int index = 0;
        var flags = SourceFeatures.None;
        foreach (var (flag, name) in FeatureOrder)
        {
            if (index == features.GetArrayLength()) break;
            var item = features[index];
            if (item.ValueKind != JsonValueKind.String || !item.ValueEquals(name)) continue;
            flags |= flag;
            index++;
        }
        if (index != features.GetArrayLength()) throw new InvalidDataException(FeatureMismatch);
        return flags;
    }

    // Only the binder can tell whether an application of an imported
    // template puts a locally owned collection inside another element.
    private bool HasPrivateCollections { get; init; }

    private byte[] WithFeatures(byte[] payload)
    {
        var features = scoped == null ? Features(library.Root) : Features(scoped.Units);
        if (HasPrivateCollections) features |= SourceFeatures.PrivateCollections;
        if (features == SourceFeatures.None) return payload;
        var root = JsonElement.Parse(payload);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", FeatureSchema);
            writer.WriteString("profile", root.GetProperty("schema").GetString());
            writer.WriteStartArray("features");
            foreach (var (flag, name) in FeatureOrder)
                if (features.HasFlag(flag)) writer.WriteStringValue(name);
            writer.WriteEndArray();
            foreach (var field in root.EnumerateObject())
                if (!field.NameEquals("schema")) field.WriteTo(writer);
            writer.WriteEndObject();
        }
        if (stream.Length > MaxBytes) throw new InvalidDataException("Module exceeds 4 MiB.");
        return stream.ToArray();
    }

    private static string Profile(JsonElement doc, GiveTextMode mode)
    {
        string schema = doc.GetProperty("schema").GetString()!;
        if (schema != FeatureSchema) return schema;
        if (mode != GiveTextMode.Inline)
            throw new InvalidDataException("GV2133: Modules with source features require current Give.");
        if (!doc.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.String ||
            profile.GetString() is not { } value || value == FeatureSchema)
            throw new InvalidDataException(FeatureMismatch);
        _ = ReadFeatures(doc);
        return value;
    }
}
