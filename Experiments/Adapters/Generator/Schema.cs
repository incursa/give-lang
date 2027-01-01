// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Adapters;

internal sealed record Input(string Name, string Parameter, string Kind, string? Nominal = null,
    string? Presence = null, int? Min = null, int? Max = null);
internal sealed record Output(string Name, string Kind, int? Min = null, int? Max = null,
    string? WhenPresent = null, string[]? Product = null);
internal sealed record Callback(string Name, string Input, string Output, string Effect,
    string? SecondInput = null, int? Min = null, int? Max = null);
internal sealed record Rejection(int Code, string Reason);
internal sealed record Contract(string Schema, string Assembly, string Type, string Export, string Namespace,
    string Facade, string Request, Input[] Inputs, Callback[] Callbacks, int Version, string Response,
    Output[] Outputs, Rejection[] Rejections)
{
    public bool IsAsync() => Callbacks.Any(c => c.Effect == "read");
    public IEnumerable<string> Nominals() => Inputs.Select(x => x.Nominal).OfType<string>().Distinct(StringComparer.Ordinal);
}

internal static class Schema
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static Contract Load(byte[] api, byte[] schema)
    {
        var options = new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 };
        using var doc = JsonDocument.Parse(schema, options);
        RejectNulls(doc.RootElement);
        var contract = doc.RootElement.Deserialize<Contract>(Json) ?? throw new InvalidDataException("Expected schema object.");
        Validate(contract);
        using var manifest = JsonDocument.Parse(api, options);
        Match(contract, manifest.RootElement);
        return contract;
    }

    private static void RejectNulls(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Null)
            throw new InvalidDataException("Omit optional schema fields instead of supplying null.");
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var field in element.EnumerateObject()) RejectNulls(field.Value);
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectNulls(item);
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    // Restrict emitted public names to an ASCII subset disjoint from C# keywords.
    private static void Name(string name, bool parameter = false)
    {
        Require(name.Length is > 0 and <= 100 && (char.IsAsciiLetterUpper(name[0]) ||
            parameter && char.IsAsciiLetterLower(name[0])) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && name is not ("Clone" or "Deconstruct" or "Equals" or "GetHashCode" or "ToString" or "GetType"
                or "Finalize" or "MemberwiseClone" or "PrintMembers" or "EqualityContract" or "System"),
            $"Invalid or reserved identifier '{name}'.");
    }

    private static void Validate(Contract c)
    {
        Require(c.Schema == "monadsharp.adapter.v1" && c.Version > 0, "Expected adapter.v1 and positive receipt version.");
        Require(c.Inputs.Length is >= 1 and <= 32 && c.Outputs.Length is >= 1 and <= 32 &&
            c.Rejections.Length is >= 1 and <= 32 && c.Callbacks.Length <= 16, "Invalid contract dimensions.");
        foreach (var path in new[] { c.Assembly, c.Type, c.Namespace })
        {
            Require(path.Length <= 200, "Qualified name exceeds 200 characters.");
            foreach (var part in path.Split('.')) Name(part);
        }
        Name(c.Export);
        Require(c.Type != c.Namespace && !c.Namespace.StartsWith(c.Type + ".", StringComparison.Ordinal),
            "Library type conflicts with facade namespace.");

        var names = new HashSet<string>(StringComparer.Ordinal)
        {
            "Decision", "Rejection", "Approved", "Rejected", "Request", "Response", "Value", "Version",
            "Invoke", "InvokeAsync", "Decode", "Number", "Token", "Optional", "Bound", "Code"
        };
        void Declare(string name)
        {
            Name(name);
            Require(names.Add(name), $"Conflicting name '{name}'.");
        }
        foreach (var name in new[] { c.Facade, c.Request, c.Response }.Concat(c.Nominals())) Declare(name);

        // A generated type cannot also name the library class or one of its namespaces.
        if (c.Type.StartsWith(c.Namespace + ".", StringComparison.Ordinal))
        {
            string next = c.Type[(c.Namespace.Length + 1)..].Split('.')[0];
            Require(!names.Contains(next), $"Library type collides with generated '{next}'.");
        }
        var parameters = new HashSet<string>(StringComparer.Ordinal) { "cancellationToken" };
        void Parameter(string name)
        {
            Name(name, parameter: true);
            Require(parameters.Add(name), $"Duplicate ABI parameter '{name}'.");
        }
        var numeric = new HashSet<string>(StringComparer.Ordinal);
        var optional = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in c.Inputs)
        {
            Declare(input.Name);
            Require(input.Kind is "int" or "text", $"Unsupported request kind for {input.Name}.");
            Bounds(input.Name, input.Kind, input.Min, input.Max);
            if (input.Presence != null)
            {
                Require(input.Kind == "int" && input.Nominal == null, "Only plain int inputs support presence flags.");
                Parameter(input.Presence);
                optional.Add(input.Name);
            }
            else if (input.Nominal != null) Require(input.Kind == "int", "Nominal IDs require int.");
            else if (input.Kind == "int") numeric.Add(input.Name);
            Parameter(input.Parameter);
        }
        Require(parameters.Count <= 33, "At most 32 flattened source parameters.");
        foreach (var callback in c.Callbacks)
        {
            Declare(callback.Name);
            Parameter(callback.Name);
            Require(callback.Effect is "pure" or "read", $"Unknown effect on {callback.Name}.");
            foreach (var kind in new[] { callback.Input, callback.Output, callback.SecondInput ?? "int" })
                Require(kind is "int" or "text" or "bytes" or "lines", $"Unknown kind on {callback.Name}.");
            Bounds(callback.Name, callback.Output, callback.Min, callback.Max);
        }
        foreach (var field in c.Outputs)
        {
            Declare(field.Name);
            Require(field.Kind is "int" or "text", $"Unsupported response kind for {field.Name}.");
            Bounds(field.Name, field.Kind, field.Min, field.Max);
            if (field.WhenPresent != null)
                Require(field.Kind == "int" && optional.Contains(field.WhenPresent), $"Invalid whenPresent for {field.Name}.");
            if (field.Product != null)
                Require(field.Kind == "int" && field.Product.Length == 2 && field.Product.All(numeric.Contains),
                    $"Product on {field.Name} requires two earlier plain integers.");
            if (field.Kind == "int") numeric.Add(field.Name);
        }
        var codes = new HashSet<int>();
        foreach (var reason in c.Rejections)
        {
            Declare(reason.Reason);
            Require(reason.Code > 0 && codes.Add(reason.Code), "Rejection codes must be distinct and positive.");
        }
    }

    private static void Bounds(string name, string kind, int? min, int? max) =>
        Require(kind == "int" ? !(min > max) : min == null && max == null, $"Invalid bounds for {name}.");

    private static void Match(Contract c, JsonElement root)
    {
        Require(root.GetProperty("schema").GetString() == "monadsharp.library.v1" &&
            root.GetProperty("assembly").GetString() == c.Assembly && root.GetProperty("type").GetString() == c.Type,
            "Library schema, assembly or type mismatch.");
        var exports = root.GetProperty("exports").EnumerateArray()
            .Where(x => x.GetProperty("name").GetString() == c.Export).ToArray();
        Require(exports.Length == 1, $"Expected exactly one export named {c.Export}.");
        var export = exports[0];
        Require(export.GetProperty("returnKind").GetString() == "lines" &&
            export.GetProperty("isAsync").GetBoolean() == c.IsAsync(), "Expected lines result and matching async mode.");
        var parameters = new List<object>();
        foreach (var item in c.Inputs)
        {
            if (item.Presence != null) parameters.Add(new { name = item.Presence, kind = "int" });
            parameters.Add(new { name = item.Parameter, kind = item.Kind });
        }
        var callbacks = c.Callbacks.Select(x => new { x.Name, x.Input, x.SecondInput, x.Output, x.Effect });
        Require(JsonElement.DeepEquals(export.GetProperty("parameters"), JsonSerializer.SerializeToElement(parameters, Json)),
            $"Parameter names, kinds or order differ for {c.Export}.");
        Require(JsonElement.DeepEquals(export.GetProperty("clrImports"), JsonSerializer.SerializeToElement(callbacks, Json)),
            $"Callback signatures or order differ for {c.Export}.");
    }
}
