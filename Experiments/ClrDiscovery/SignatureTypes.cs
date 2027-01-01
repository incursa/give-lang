// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Monad.ClrDiscovery;

// The spelling is diagnostic only. A type defined by the scanned DLL must never
// acquire a framework role just by having a familiar namespace and name.
internal enum Role { Other, Byte, Cancellation, TaskDefinition, Task, ByRef }

internal sealed record Shape(string Display, string? Kind = null, Role Role = Role.Other)
{
    // A Task<T> carries the output kind but is never itself a data argument.
    internal bool IsValue => Kind != null && Role == Role.Other;
}

internal sealed class SignatureTypes : ISignatureTypeProvider<Shape, object?>
{
    public Shape GetPrimitiveType(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Int32 => new("int", "int"),
        PrimitiveTypeCode.String => new("string", "text"),
        PrimitiveTypeCode.Byte => new("byte", Role: Role.Byte),
        _ => new(code.ToString())
    };

    public Shape GetSZArrayType(Shape element) => new(element.Display + "[]", element switch
    {
        { Role: Role.Byte } => "bytes",
        { Kind: "text", Role: Role.Other } => "lines",
        _ => null
    });

    public Shape GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeReference(handle);
        string name = Qualified(reader, type.Namespace, type.Name);
        if (type.ResolutionScope.Kind != HandleKind.AssemblyReference)
            return new(name);

        if (name is not ("System.Threading.CancellationToken" or "System.Threading.Tasks.Task`1"))
            return new(name);
        var reference = reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
        // Recognize ordinary framework references without resolving forwarded types.
        var token = Convert.ToHexString(reader.GetBlobBytes(reference.PublicKeyOrToken));
        bool framework = (reader.GetString(reference.Name), token) switch
        {
            ("System.Runtime" or "System.Threading" or "System.Threading.Tasks", "B03F5F7F11D50A3A") => true,
            ("System.Private.CoreLib", "7CEC85D7BEA7798E") => true,
            ("mscorlib", "B77A5C561934E089") => true,
            ("netstandard", "CC7B13FFCD2DDD51") => true,
            _ => false
        };
        if (!framework) return new(name);
        return name switch
        {
            "System.Threading.CancellationToken" when rawTypeKind == (byte)SignatureTypeKind.ValueType =>
                new("global::System.Threading.CancellationToken", Role: Role.Cancellation),
            "System.Threading.Tasks.Task`1" when rawTypeKind == (byte)SignatureTypeKind.Class =>
                new("global::System.Threading.Tasks.Task", Role: Role.TaskDefinition),
            _ => new(name)
        };
    }

    public Shape GetGenericInstantiation(Shape definition, ImmutableArray<Shape> arguments)
    {
        string display = definition.Display + "<" + string.Join(", ", arguments.Select(a => a.Display)) + ">";
        if (definition.Role != Role.TaskDefinition || arguments.Length != 1) return new(display);
        var value = arguments[0];
        return new(display, value.IsValue ? value.Kind : null, Role.Task);
    }

    private static string Qualified(MetadataReader reader, StringHandle ns, StringHandle name) =>
        ns.IsNil ? reader.GetString(name) : reader.GetString(ns) + "." + reader.GetString(name);

    public Shape GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var type = reader.GetTypeDefinition(handle);
        return new(Qualified(reader, type.Namespace, type.Name));
    }

    // Non-vector arrays, generic parameters and indirections are not callback values.
    // Do not recursively resolve TypeSpec references, including cyclic metadata.
    public Shape GetTypeFromSpecification(MetadataReader reader, object? context,
        TypeSpecificationHandle handle, byte rawTypeKind) => new("<type specification>");
    public Shape GetArrayType(Shape element, ArrayShape shape) => new($"{element.Display}[rank {shape.Rank}]");
    public Shape GetByReferenceType(Shape element) => new("ref " + element.Display, Role: Role.ByRef);
    public Shape GetPointerType(Shape element) => new(element.Display + "*");
    public Shape GetFunctionPointerType(MethodSignature<Shape> signature) => new("delegate*");
    public Shape GetGenericMethodParameter(object? context, int index) => new("!!" + index);
    public Shape GetGenericTypeParameter(object? context, int index) => new("!" + index);
    public Shape GetModifiedType(Shape modifier, Shape value, bool required) =>
        new($"modified {value.Display}", Role: value.Role == Role.ByRef ? Role.ByRef : Role.Other);
    public Shape GetPinnedType(Shape element) => new("pinned " + element.Display);
}
