// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace Monad.Apps;

/// <summary>Emits the arithmetic for a verified app graph. The host schedules nodes,
/// supplies values (including the selected input), performs I/O and records failures.</summary>
public static class Cil
{
    /// <summary>Build a .NET library exposing Monad.Generated.App.Eval(int index, int a, int b).</summary>
    public static byte[] Emit(Flow graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (graph.Nodes.Length is < 1 or > 256)
            throw new InvalidDataException("Expected an app with 1 to 256 nodes.");

        var il = new InstructionEncoder(new BlobBuilder(), new ControlFlowBuilder());
        var cases = new LabelHandle[graph.Nodes.Length];
        var zero = il.DefineLabel();
        for (int i = 0; i < cases.Length; i++) cases[i] = il.DefineLabel();
        il.LoadArgument(0);
        var dispatch = il.Switch(cases.Length);
        foreach (var target in cases) dispatch.Branch(target);

        // Out-of-range indices fall through. A zero here never authorizes a failed node.
        il.MarkLabel(zero);
        il.LoadConstantI4(0);
        il.OpCode(ILOpCode.Ret);

        for (int i = 0; i < cases.Length; i++)
        {
            var node = graph.Nodes[i];
            il.MarkLabel(cases[i]);
            switch (node.Op)
            {
                case "const":
                    il.LoadConstantI4(node.Value ?? throw new InvalidDataException($"Missing literal at {node.Id}."));
                    break;
                case "copy" or "check" or "select" or "write" or "read":
                    il.LoadArgument(1);
                    break;
                case "fail":
                    il.LoadConstantI4(0);
                    break;
                case "div" or "mod":
                    il.LoadArgument(2);
                    il.Branch(ILOpCode.Brfalse, zero);
                    // Widen before signed division so MIN / -1 fits. Unchecked narrowing
                    // wraps its quotient to MIN and preserves the zero remainder.
                    il.LoadArgument(1);
                    il.OpCode(ILOpCode.Conv_i8);
                    il.LoadArgument(2);
                    il.OpCode(ILOpCode.Conv_i8);
                    il.OpCode(node.Op == "div" ? ILOpCode.Div : ILOpCode.Rem);
                    il.OpCode(ILOpCode.Conv_i4);
                    break;
                default:
                    var op = node.Op switch
                    {
                        "add" => ILOpCode.Add,
                        "sub" => ILOpCode.Sub,
                        "mul" => ILOpCode.Mul,
                        "less" => ILOpCode.Clt,
                        _ => throw new NotSupportedException($"Unsupported app operation '{node.Op}' at {node.Id}.")
                    };
                    il.LoadArgument(1);
                    il.LoadArgument(2);
                    il.OpCode(op);
                    break;
            }
            il.OpCode(ILOpCode.Ret);
        }

        return BuildAssembly(il);
    }

    private static byte[] BuildAssembly(InstructionEncoder il)
    {
        var bodies = new BlobBuilder();
        int offset = new MethodBodyStreamEncoder(bodies).AddMethodBody(il, maxStack: 2);
        // Hash the encoded method after the switch and branch targets have been fixed up.
        var name = "Monad.Generated.App." + Convert.ToHexString(SHA256.HashData(bodies.ToArray()));
        var metadata = new MetadataBuilder();
        var mvid = metadata.ReserveGuid();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), mvid.Handle, default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0),
            default, default, 0, AssemblyHashAlgorithm.Sha256);

        var core = typeof(object).Assembly.GetName();
        var reference = metadata.AddAssemblyReference(metadata.GetOrAddString(core.Name!), core.Version!,
            default, metadata.GetOrAddBlob(core.GetPublicKeyToken()!), 0, default);
        var objectType = metadata.AddTypeReference(reference, metadata.GetOrAddString("System"),
            metadata.GetOrAddString("Object"));

        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature().Parameters(3, result => result.Type().Int32(), args =>
        {
            args.AddParameter().Type().Int32();
            args.AddParameter().Type().Int32();
            args.AddParameter().Type().Int32();
        });
        var first = metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("index"), 1);
        metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("a"), 2);
        metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("b"), 3);
        var method = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static |
            MethodAttributes.HideBySig, MethodImplAttributes.IL, metadata.GetOrAddString("Eval"),
            metadata.GetOrAddBlob(signature), offset, first);

        var field = MetadataTokens.FieldDefinitionHandle(1);
        metadata.AddTypeDefinition(TypeAttributes.NotPublic, default, metadata.GetOrAddString("<Module>"),
            default, field, method);
        metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed,
            metadata.GetOrAddString("Monad.Generated"), metadata.GetOrAddString("App"),
            objectType, field, method);

        var pe = new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata),
            bodies, deterministicIdProvider: ContentId);
        var image = new BlobBuilder();
        var id = pe.Serialize(image);
        new BlobWriter(mvid.Content).WriteGuid(id.Guid);
        return image.ToArray();
    }

    private static BlobContentId ContentId(IEnumerable<Blob> blobs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var blob in blobs) hash.AppendData(blob.GetBytes().AsSpan());
        return BlobContentId.FromHash(hash.GetHashAndReset());
    }
}
