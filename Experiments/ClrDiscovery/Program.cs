// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Monad.ClrDiscovery;

internal sealed record Declaration(string Name, string Input, string? SecondInput, string Output);
internal sealed record Proposal(Declaration Manifest, string RequiredEffect, string Adapter);
internal sealed record Entry(string Token, string DeclaringType, string Name, string Signature,
    bool Compatible, string[] Reasons, Proposal? Proposal);
internal sealed record Report(string Schema, string Assembly, List<Entry> Methods);

internal static class Program
{
    private const string Schema = "monadsharp.clr-discovery.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static int Main(string[] args)
    {
        try
        {
            if (args is not ["scan", { Length: > 0 } path])
                throw new ArgumentException("Usage: Monad.ClrDiscovery scan FILE.dll");
            var report = Scan(path);
            JsonSerializer.Serialize(Console.OpenStandardOutput(), report, Json);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            BadImageFormatException or ArgumentException or InvalidOperationException or
            NotSupportedException or OverflowException or InvalidDataException)
        {
            JsonSerializer.Serialize(Console.OpenStandardError(), new { schema = Schema, error = error.Message }, Json);
            return 1;
        }
    }

    private static Report Scan(string path)
    {
        using var input = File.OpenRead(path);
        using var pe = new PEReader(input, PEStreamOptions.PrefetchMetadata);
        if (!pe.HasMetadata) throw new InvalidDataException("Expected a managed PE file.");
        var reader = pe.GetMetadataReader(MetadataReaderOptions.None);
        if (!reader.IsAssembly) throw new InvalidDataException("Expected an assembly manifest.");
        var report = new Report(Schema, reader.GetString(reader.GetAssemblyDefinition().Name), []);
        var decoder = new SignatureTypes();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            var attrs = method.Attributes;
            if ((attrs & MethodAttributes.MemberAccessMask) != MethodAttributes.Public) continue;

            string name = reader.GetString(method.Name);
            string token = MetadataTokens.GetToken(handle).ToString("X8");
            var reasons = new List<string>();
            if (!attrs.HasFlag(MethodAttributes.Static)) reasons.Add("instance");
            if (attrs.HasFlag(MethodAttributes.SpecialName)) reasons.Add("special-name");
            if (attrs.HasFlag(MethodAttributes.Abstract)) reasons.Add("abstract");
            if (attrs.HasFlag(MethodAttributes.PinvokeImpl)) reasons.Add("native-import");
            if (IsUnmanagedOnly(reader, method)) reasons.Add("unmanaged-only");
            if (method.GetGenericParameters().Count != 0) reasons.Add("generic-method");

            var parts = TypePath(reader, method.GetDeclaringType(), reasons);
            string declaringType = string.Join(".", parts);
            parts.Add(name);
            if (!parts.All(IsIdentifier)) reasons.Add("unsupported-identifier");

            string signature;
            Proposal? proposal = null;
            if (reader.GetBlobReader(method.Signature).Length > 1024)
            {
                signature = "<signature exceeds 1024 bytes>";
                reasons.Add("signature-limit");
            }
            else
            {
                var sig = method.DecodeSignature(decoder, null);
                string parameters = string.Join(", ", sig.ParameterTypes.Select(t => t.Display));
                signature = $"{sig.ReturnType.Display} {name}({parameters})";
                proposal = Describe(sig, parts, token, reasons);
            }
            report.Methods.Add(new("0x" + token, declaringType, name, signature,
                proposal != null, [.. reasons], proposal));
        }
        return report;
    }

    // UnmanagedCallersOnly looks like a normal static signature but C# cannot
    // convert it to a managed delegate. Read the attribute reference, never its code.
    private static bool IsUnmanagedOnly(MetadataReader reader, MethodDefinition method)
    {
        foreach (var handle in method.GetCustomAttributes())
        {
            var ctor = reader.GetCustomAttribute(handle).Constructor;
            if (ctor.Kind != HandleKind.MemberReference) continue;
            var parent = reader.GetMemberReference((MemberReferenceHandle)ctor).Parent;
            if (parent.Kind != HandleKind.TypeReference) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)parent);
            if (reader.StringComparer.Equals(type.Namespace, "System.Runtime.InteropServices") &&
                reader.StringComparer.Equals(type.Name, "UnmanagedCallersOnlyAttribute")) return true;
        }
        return false;
    }

    private static List<string> TypePath(MetadataReader reader, TypeDefinitionHandle handle, List<string> reasons)
    {
        var parts = new Stack<string>();
        bool visible = true, generic = false;
        while (!handle.IsNil)
        {
            if (parts.Count >= 128) throw new InvalidDataException("Invalid or excessive nested type depth.");
            var type = reader.GetTypeDefinition(handle);
            parts.Push(reader.GetString(type.Name));
            generic |= type.GetGenericParameters().Count != 0;
            handle = type.GetDeclaringType();
            visible &= (type.Attributes & TypeAttributes.VisibilityMask) ==
                (handle.IsNil ? TypeAttributes.Public : TypeAttributes.NestedPublic);
            if (handle.IsNil && !type.Namespace.IsNil)
                foreach (string part in reader.GetString(type.Namespace).Split('.').Reverse()) parts.Push(part);
        }
        if (!visible) reasons.Add("inaccessible-type");
        if (generic) reasons.Add("generic-type");
        return [.. parts];
    }

    // Use verbatim C# identifiers for keywords. Never splice arbitrary metadata
    // strings into the example code.
    private static bool IsIdentifier(string value) => value.Length > 0 &&
        (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static Proposal? Describe(MethodSignature<Shape> sig, List<string> parts, string token,
        List<string> reasons)
    {
        if (sig.Header.CallingConvention != SignatureCallingConvention.Default)
            reasons.Add("calling-convention");
        var result = sig.ReturnType;
        var parameters = sig.ParameterTypes;
        if (result.Role == Role.ByRef || parameters.Any(p => p.Role == Role.ByRef))
            reasons.Add("by-ref");
        bool read = result.Role == Role.Task;
        bool tokenLast = parameters.Length > 0 && parameters[^1].Role == Role.Cancellation;
        if (read && !tokenLast) reasons.Add("missing-final-cancellation-token");
        int count = parameters.Length - (read && tokenLast ? 1 : 0);
        if (count is not (1 or 2)) reasons.Add("arity");
        if (parameters.Take(count).Any(p => p.Role == Role.Cancellation))
            reasons.Add("unexpected-cancellation-token");
        if (parameters.Take(count).Any(p => !p.IsValue && p.Role != Role.Cancellation))
            reasons.Add("unsupported-input");
        if (result.Kind == null) reasons.Add("unsupported-output");
        if (reasons.Count != 0) return null;

        // Unique within this assembly scan. The caller chooses a stable project
        // name and explicitly adds an effect only after reviewing the behavior.
        string method = parts[^1];
        string alias = $"Clr_{method[..Math.Min(method.Length, 180)]}_{token}";
        var manifest = new Declaration(alias, parameters[0].Kind!, count == 2 ? parameters[1].Kind : null, result.Kind!);
        string types = string.Join(", ", parameters.Select(p => p.Display).Append(result.Display));
        string target = "global::" + string.Join(".", parts.Select(part => "@" + part));
        return new(manifest, read ? "read" : "pure", $"global::System.Func<{types}> {alias} = {target};");
    }
}
